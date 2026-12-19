// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.ColorProfiles.WorkingSpaces;
using SixLabors.ImageSharp.Formats.Jxl.Components.Butteraugli;
using SixLabors.ImageSharp.Formats.Jxl.Components.ColorConverters;
using SixLabors.ImageSharp.Formats.Jxl.Components.Decoder;
using SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;
using SixLabors.ImageSharp.Formats.Jxl.Components.Modular;
using SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;
using SixLabors.ImageSharp.IO;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata.Profiles.Cicp;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Jxl;

/// <summary>
/// Coordinates modular and VarDCT frame encoding and writes the image and frame headers.
/// </summary>
internal sealed partial class JxlEncoderCore : IDisposable
{
    /// <summary>
    /// The width and height of a coding group for the default modular group shift.
    /// </summary>
    public const int GroupDimension = 256;

    /// <summary>
    /// The signed sample storage: one group plane for each component of a fast lossless frame, or one carrier row for the supplied
    /// alpha of another frame. Null when the frame needs neither.
    /// </summary>
    private readonly Buffer2D<int>? samples;

    /// <summary>
    /// The region of <see cref="samples"/>.
    /// </summary>
    private readonly Buffer2DRegion<int> sampleRegion;

    /// <summary>
    /// The group layout of the current frame. The coding group size is <see cref="GroupDimension"/> for VarDCT and fast lossless frames,
    /// else 128, 256 or 512 by the frame size. <see cref="SetFrameBounds"/> sets it for each frame.
    /// </summary>
    private FrameLayout layout;

    /// <summary>
    /// Whether libjxl encodes the current frame in its streaming mode. See <see cref="UsesStreamingEncoding"/>.
    /// </summary>
    private bool streaming;

    /// <summary>
    /// The configuration of the source image.
    /// </summary>
    private readonly Configuration configuration;

    /// <summary>
    /// The area of the image canvas that the current frame covers. An animation frame can cover only the pixels that changed.
    /// The frame writers read the source pixels in this area and code a frame of its size.
    /// </summary>
    private Rectangle frameBounds;

    /// <summary>
    /// One converted pixel row, reused before the next source row is read.
    /// </summary>
    private readonly IMemoryOwner<Vector4> pixelRow;

    /// <summary>
    /// Component rows and optional ICC scratch, reused before the next source row.
    /// </summary>
    private readonly IMemoryOwner<float> floatRows;

    /// <summary>
    /// The allocator of the scratch buffers of the entropy streams.
    /// </summary>
    private readonly MemoryAllocator memoryAllocator;

    /// <summary>
    /// The work buffers of the entropy code search. All entropy-coded streams of the image use them one after the other, so each buffer
    /// is allocated once and grows only for a larger code.
    /// </summary>
    private readonly EntropyScratch entropyScratch;

    /// <summary>
    /// The tree learner of the modular streams. All trees of the image use its work buffers one after the other.
    /// </summary>
    private readonly JxlModularTreeLearner treeLearner;

    /// <summary>
    /// The tree storage of the streams with local trees, or <see langword="null"/> before the first local tree.
    /// </summary>
    private JxlModularEncoderTree? localTree;

    /// <summary>
    /// The ordered byte lengths of the completed frame sections.
    /// </summary>
    private readonly IMemoryOwner<uint> sectionSizes;

    /// <summary>
    /// The coding groups of the current frame in the order of their sections, or <see langword="null"/> when every frame keeps the
    /// natural order. A progressive frame writes its groups center first. The buffer holds the group count of the full frame, and
    /// <see cref="SetFrameBounds"/> fills the first <see cref="FrameLayout.GroupCount"/> entries for each frame.
    /// </summary>
    private readonly IMemoryOwner<int>? groupOrder;

    /// <summary>
    /// The encoded image dimensions.
    /// </summary>
    private readonly Size size;

    /// <summary>
    /// The retained EXIF orientation, or normal orientation when metadata is omitted.
    /// </summary>
    private readonly ushort orientation;

    /// <summary>
    /// The selected color model.
    /// </summary>
    private readonly JxlColorType colorType;

    /// <summary>
    /// The declared color sample precision.
    /// </summary>
    private readonly JxlBitDepth bitDepth;

    /// <summary>
    /// The declared alpha sample precision.
    /// </summary>
    private readonly JxlBitDepth alphaBitDepth;

    /// <summary>
    /// Whether the frame stores alpha samples.
    /// </summary>
    private readonly bool hasAlpha;

    /// <summary>
    /// Whether original-color output contains the ICC profile's black device component.
    /// </summary>
    private readonly bool hasBlack;

    /// <summary>
    /// The declared precision of the black device component.
    /// </summary>
    private readonly JxlBitDepth blackBitDepth;

    /// <summary>
    /// The retained optional alpha label.
    /// </summary>
    private readonly string alphaName;

    /// <summary>
    /// The retained optional black-component label.
    /// </summary>
    private readonly string blackName;

    /// <summary>
    /// Whether color samples are associated with alpha.
    /// </summary>
    private readonly bool alphaAssociated;

    /// <summary>
    /// The number of entries in the section table of the current frame.
    /// </summary>
    private int sectionCount;

    /// <summary>
    /// The width of the reusable group storage.
    /// </summary>
    private readonly int groupWidth;

    /// <summary>
    /// The height of each component plane in the reusable group storage.
    /// </summary>
    private readonly int groupHeight;

    /// <summary>
    /// The number of color components before alpha.
    /// </summary>
    private readonly int colorComponents;

    /// <summary>
    /// The total number of stored color and alpha components.
    /// </summary>
    private readonly int componentCount;

    /// <summary>
    /// The encoded descriptors: explicit input channels first, followed by missing pixel-derived channels.
    /// </summary>
    private readonly JxlExtraChannelMetadata[] extraChannels;

    /// <summary>
    /// The first supplied alpha channel, or minus one when pixels supply alpha.
    /// </summary>
    private readonly int suppliedAlphaIndex = -1;

    /// <summary>
    /// The encoded index of pixel-derived alpha, or minus one when no derived alpha is written.
    /// </summary>
    private readonly int derivedAlphaIndex = -1;

    /// <summary>
    /// The encoded index of profile-derived black, or minus one when no derived black is written.
    /// </summary>
    private readonly int derivedBlackIndex = -1;

    /// <summary>
    /// The quantized and expanded primary alpha used by working colors when its input is reduced.
    /// </summary>
    private readonly Buffer2D<float>? expandedAlpha;

    /// <summary>
    /// The retained format filter workspace for reduced primary alpha.
    /// </summary>
    private readonly JxlUpsampler? alphaUpsampler;

    /// <summary>
    /// The source frame currently supplying borrowed extra-channel buffers.
    /// </summary>
    private int sourceFrameIndex;

    /// <summary>
    /// The allocator-backed payload retained until its section lengths and bytes have been written.
    /// </summary>
    private readonly ChunkedMemoryStream payload;

    /// <summary>
    /// The settings retained for this operation.
    /// </summary>
    private readonly JxlEncoder encoder;

    /// <summary>
    /// The payload stream during section construction, then the codestream destination during final emission.
    /// </summary>
    private Stream outputStream;

    /// <summary>
    /// The caller's stream when the output uses the container. Then the codestream bytes go to <see cref="codestream"/> until
    /// their box size is known. Otherwise <see langword="null"/>.
    /// </summary>
    private Stream? containerStream;

    /// <summary>
    /// The retained codestream bytes of the next codestream box when the output uses the container.
    /// </summary>
    private ChunkedMemoryStream? codestream;

    /// <summary>
    /// The number of partial codestream boxes written so far. It is the index of the next partial box.
    /// </summary>
    private uint partialCodestreamCount;

    /// <summary>
    /// The number of codestream bytes in the codestream boxes written so far. The frame index uses it for the frame offsets.
    /// </summary>
    private long codestreamLength;

    /// <summary>
    /// The EXIF data of the container, without the 4-byte TIFF header offset that starts the EXIF box, or <see langword="null"/>.
    /// </summary>
    private byte[]? exifData;

    /// <summary>
    /// The XMP payload of the container, or <see langword="null"/>.
    /// </summary>
    private byte[]? xmpPayload;

    /// <summary>
    /// The original compatible output profile, retained without a clone or a changed rendering intent.
    /// </summary>
    private readonly IccProfile? profile;

    /// <summary>
    /// The encoded profile bytes borrowed or serialized once for the image header and level selection.
    /// </summary>
    private readonly ReadOnlyMemory<byte> profileData;

    /// <summary>
    /// Whether the declared samples fit the format's signed 16-bit modular storage promise.
    /// </summary>
    private readonly bool narrowSamples;

    /// <summary>
    /// Whether the frame uses the fast lossless mode: effort 1, lossless, not progressive, one frame, and only color and alpha channels of
    /// the same depth: integers of 8 or 16 bits, or binary16 floats as their 16-bit patterns. libjxl uses its fast lossless mode only at
    /// effort 1 for these images. An animation, integers of another depth, or a frame index use the modular frame writer at effort 1,
    /// as in libjxl.
    /// </summary>
    private readonly bool fastLossless;

    /// <summary>
    /// The effort of the frame tools. libjxl handles effort 1 only in its fast lossless mode. It codes every other frame at effort 2.
    /// </summary>
    private readonly int effort;

    /// <summary>
    /// Whether image features or displayed frame rates require a Level 10 container declaration.
    /// </summary>
    private bool requiresLevelTen;

    /// <summary>
    /// The prepared transform from working sRGB pixels into the embedded profile's device values.
    /// </summary>
    private readonly ColorProfileConverter? profileConverter;

    /// <summary>
    /// The paired converter selected once for the encoded color model.
    /// </summary>
    private readonly JxlColorConverterBase colorConverter;

    /// <summary>
    /// The compact encoding's serialized reference white.
    /// </summary>
    private readonly CieXyChromaticityCoordinates whitePoint;

    /// <summary>
    /// The compact RGB encoding's serialized primaries.
    /// </summary>
    private readonly RgbPrimariesChromaticityCoordinates primaries;

    /// <summary>
    /// The compact transfer function used when no explicit gamma is present.
    /// </summary>
    private readonly CicpTransferCharacteristics transferCharacteristics;

    /// <summary>
    /// The serialized compression exponent, in ten-millionths, or null for a named transfer function.
    /// </summary>
    private readonly uint? gamma;

    /// <summary>
    /// The rendering intent for a compact original or suggested output encoding.
    /// </summary>
    private readonly IccRenderingIntent renderingIntent;

    /// <summary>
    /// The serialized reference intensity in nits, shared by the color transform and tone-mapping header.
    /// </summary>
    private readonly float intensityTarget;

    /// <summary>
    /// Whether lossy coding transforms working RGB into XYB.
    /// </summary>
    private readonly bool usesXyb;

    /// <summary>
    /// The perceptual distance of lossy coding, or zero for lossless coding. A smaller positive distance than 0.05, the libjxl minimum
    /// distance, is raised to 0.05.
    /// </summary>
    private readonly float distance;

    /// <summary>
    /// The factor by which the decoder upsamples the color of each frame: 1, or 2 for a lossy frame at a distance of 10 or more.
    /// </summary>
    private readonly int resampling;

    /// <summary>
    /// The forward transform workspace and retained coefficients of the current lossy VarDCT frame. The core owns one instance with the
    /// image size. A cropped animation frame replaces it with an instance of the frame size while that frame is written.
    /// </summary>
    private JxlVarDctEncoder? varDct;

    /// <summary>
    /// The XYB transform of lossy coding, with the intensity target of the image.
    /// </summary>
    private readonly XybTransform xybTransform;

    /// <summary>
    /// Whether lossy coding gives the cleared colors of invisible samples the mean color of their neighbors.
    /// </summary>
    private readonly bool smoothsInvisible;

    /// <summary>
    /// Whether the current frame has patches. The frame writer sets it before <see cref="WriteFrameHeader"/> writes the patch flag.
    /// </summary>
    private bool hasPatches;

    /// <summary>
    /// Whether the image contains a displayed frame sequence.
    /// </summary>
    private bool animated;

    /// <summary>
    /// The numerator of the sequence clock in ticks per second.
    /// </summary>
    private uint ticksPerSecondNumerator;

    /// <summary>
    /// The denominator of the sequence clock in ticks per second.
    /// </summary>
    private uint ticksPerSecondDenominator;

    /// <summary>
    /// The number of sequence plays; zero repeats indefinitely.
    /// </summary>
    private readonly uint repeatCount;

    /// <summary>
    /// The low-order bits waiting for byte emission.
    /// </summary>
    private ulong bits;

    /// <summary>
    /// The number of valid low-order bits in the reservoir, less than 32 between writes.
    /// </summary>
    private int pendingBits;

    /// <summary>
    /// The initialized prefix of the borrowed output byte buffer.
    /// </summary>
    private int bufferedBytes;

    /// <summary>
    /// Initializes a new instance of the <see cref="JxlEncoderCore"/> class for one image operation.
    /// </summary>
    /// <param name="encoder">The caller's encoder settings.</param>
    /// <param name="image">The image that supplies dimensions, metadata and the allocation configuration.</param>
    /// <param name="stream">The caller's output stream, borrowed until encoding ends.</param>
    /// <exception cref="ImageFormatException">The image dimensions or ICC profile exceed the JPEG XL Level 10 limits.</exception>
    /// <exception cref="ArgumentException">Explicit XYB coding has a lossless reconstruction distance.</exception>
    public JxlEncoderCore(JxlEncoder encoder, Image image, Stream stream)
    {
        this.encoder = encoder;
        this.outputStream = stream;
        Configuration configuration = image.Configuration;
        Size size = image.Size;

        // Level 10 permits at most 2^30 pixels per axis and 2^40 pixels in total. Reject larger images
        // before creating format metadata or renting workspace; their sizes cannot be written in the header.
        if (size.Width > (1 << 30) || size.Height > (1 << 30) || (long)size.Width * size.Height > (1L << 40))
        {
            throw new ImageFormatException($"Image is too large to encode at {size.Width}x{size.Height} for JPEG XL format.");
        }

        JxlMetadata metadata = image.Metadata.GetJxlMetadata();
        JxlColorType colorType = encoder.ColorType ?? metadata.ColorType;

        // Native lossless encoding retains original color components. Explicit XYB selects its lossy
        // coding transform, so a zero distance cannot request both representations.
        Guard.IsTrue(
            encoder.ColorType != JxlColorType.Xyb || encoder.Distance > 0F,
            nameof(encoder),
            "Explicit XYB coding requires a positive reconstruction distance.");

        JxlBitDepth bitDepth = encoder.BitDepth ?? metadata.BitDepth;
        this.repeatCount = encoder.RepeatCount ?? metadata.RepeatCount;

        this.orientation = ExifOrientationMode.TopLeft;
        ExifProfile? exifProfile = image.Metadata.ExifProfile;

        if (!encoder.SkipMetadata && exifProfile?.Validate() == true
            && exifProfile.TryGetValue(ExifTag.Orientation, out IExifValue<ushort>? orientation)
            && orientation.Value is >= ExifOrientationMode.TopLeft and <= ExifOrientationMode.LeftBottom)
        {
            // The codestream's three-bit orientation takes precedence over its EXIF copy. Keep valid EXIF
            // values in that header without rotating stored pixels or changing the source profile.
            this.orientation = orientation.Value;
        }

        JxlExtraChannelMetadata? alpha = null;
        JxlExtraChannelMetadata? black = null;

        foreach (JxlExtraChannelMetadata channel in metadata.ExtraChannels)
        {
            if (channel.Type == JxlExtraChannelType.Alpha && alpha is null)
            {
                alpha = channel;
            }
            else if (channel.Type == JxlExtraChannelType.Black && black is null)
            {
                black = channel;
            }
        }

        bool suppliedBlack = false;

        for (int c = 0; c < encoder.ExtraChannels.Count; c++)
        {
            JxlExtraChannel channel = encoder.ExtraChannels[c];
            Guard.IsTrue(channel.Frames.Count == image.Frames.Count, nameof(encoder.ExtraChannels), "Each extra channel must supply every image frame.");
            int shift = channel.Metadata.DimensionShift;
            Size channelSize = new(((size.Width - 1) >> shift) + 1, ((size.Height - 1) >> shift) + 1);

            foreach (Buffer2D<float> frame in channel.Frames)
            {
                Guard.IsTrue(
                    frame.Width == channelSize.Width && frame.Height == channelSize.Height,
                    nameof(encoder.ExtraChannels),
                    "Extra-channel buffers must match their reduced image dimensions.");
            }

            if (channel.Metadata.Type == JxlExtraChannelType.Alpha && this.suppliedAlphaIndex < 0)
            {
                this.suppliedAlphaIndex = c;
                alpha = channel.Metadata;
            }

            suppliedBlack |= channel.Metadata.Type == JxlExtraChannelType.Black;
        }

        bool hasAlpha = alpha is not null || image.PixelType.AlphaRepresentation != PixelAlphaRepresentation.None;
        this.size = size;

        // XYB selects the coding transform, not an original device profile. A lossless replacement
        // uses decoded working RGB. Coding XYB keeps a gray ICC declaration when that profile requires it.
        IccProfile? sourceProfile = IccProfile.SelectValidProfile(image.Frames.RootFrame.Metadata.IccProfile, image.Metadata.IccProfile);

        // Native JPEG XL requires a complete ICC profile. Its decoder checks the profile in strict mode.
        // XYB uses the profile only to describe suggested output colors.
        if (encoder.Distance == 0F && sourceProfile is { WasRecovered: true })
        {
            sourceProfile = null;
        }

        if (colorType == JxlColorType.Other && sourceProfile == null)
        {
            if (encoder.ColorType == JxlColorType.Other)
            {
                throw new ImageFormatException("JPEG XL Other color requires a usable ICC profile.");
            }

            colorType = JxlColorType.Rgb;
        }

        // An ICC-defined request takes its color model from the profile, as in libjxl. Reuse the
        // shared ICC mapping and the metadata mapping so grayscale has one component and CMYK retains its black channel.
        // Other ICC data spaces keep Other; decoded YCbCr pixels map to RGB, but a YCbCr device profile does not.
        if (colorType == JxlColorType.Other && sourceProfile is not null
            && PixelColorTypeIccMapping.TryGetColorType(sourceProfile.Header.DataColorSpace, out PixelColorType profileColorType)
            && profileColorType is PixelColorType.Luminance or PixelColorType.RGB or PixelColorType.CMYK)
        {
            colorType = JxlMetadata.GetColorType(profileColorType);
        }

        bool useWorkingRgb = colorType == JxlColorType.Xyb && !encoder.ColorType.HasValue && encoder.Distance == 0F;
        this.colorType = colorType switch
        {
            JxlColorType.Xyb when encoder.Distance > 0F && sourceProfile?.Header.DataColorSpace == IccColorSpaceType.Gray => JxlColorType.Luminance,
            JxlColorType.Xyb => JxlColorType.Rgb,
            _ => colorType
        };

        this.bitDepth = bitDepth;
        this.usesXyb = encoder.Distance > 0;
        this.distance = this.usesXyb ? MathF.Max(encoder.Distance, .05F) : 0F;

        // As in libjxl, a lossy image at a distance of 10 or more is coded at half size. The decoder upsamples the frame by two.
        this.resampling = this.distance >= 10F ? 2 : 1;
        this.alphaBitDepth = alpha?.BitDepth ?? bitDepth;
        this.blackBitDepth = black?.BitDepth ?? bitDepth;
        this.alphaName = alpha?.Name ?? string.Empty;
        this.blackName = black?.Name ?? string.Empty;

        this.hasBlack = !this.usesXyb && this.colorType != JxlColorType.Luminance
            && sourceProfile?.Header.DataColorSpace == IccColorSpaceType.Cmyk;

        this.hasAlpha = hasAlpha;
        this.alphaAssociated = alpha?.AlphaRepresentation == PixelAlphaRepresentation.Associated;
        this.colorComponents = !this.usesXyb && !this.hasBlack && this.colorType == JxlColorType.Luminance ? 1 : 3;
        int extraCount = encoder.ExtraChannels.Count + (this.hasBlack && !suppliedBlack ? 1 : 0)
            + (hasAlpha && this.suppliedAlphaIndex < 0 ? 1 : 0);
        Guard.IsTrue(extraCount <= 256, nameof(encoder.ExtraChannels), "JPEG XL Level 10 permits at most 256 extra channels.");
        this.extraChannels = new JxlExtraChannelMetadata[extraCount];

        for (int c = 0; c < encoder.ExtraChannels.Count; c++)
        {
            this.extraChannels[c] = encoder.ExtraChannels[c].Metadata;
        }

        int derivedIndex = encoder.ExtraChannels.Count;

        if (this.hasBlack && !suppliedBlack)
        {
            this.derivedBlackIndex = derivedIndex;
            this.extraChannels[derivedIndex++] = new(JxlExtraChannelType.Black, this.blackBitDepth, PixelAlphaRepresentation.None)
            {
                Name = this.blackName
            };
        }

        if (hasAlpha && this.suppliedAlphaIndex < 0)
        {
            this.derivedAlphaIndex = derivedIndex;
            this.extraChannels[derivedIndex] = new(
                JxlExtraChannelType.Alpha,
                this.alphaBitDepth,
                this.alphaAssociated ? PixelAlphaRepresentation.Associated : PixelAlphaRepresentation.Unassociated)
            {
                Name = this.alphaName
            };
        }

        this.componentCount = this.colorComponents + extraCount;

        // Unsqueezed integers need one sign bit, and an RCT adds one bit. Squeeze reserves two further arithmetic bits, and it squeezes
        // the extra channels too. The libjxl limit of bit depth + 2 < 16 includes that original sign bit.
        int narrowBits = encoder.Progressive ? 12 : 14;
        this.narrowSamples = !this.usesXyb && bitDepth.ExponentBits == 0 && bitDepth.BitsPerSample <= narrowBits;
        this.fastLossless = encoder.Effort == 1 && !this.usesXyb && !encoder.Progressive && !this.hasBlack && encoder.ExtraChannels.Count == 0
            && image.Frames.Count == 1 && !encoder.WriteFrameIndex
            && ((bitDepth.ExponentBits == 0 && bitDepth.BitsPerSample is 8 or 16) || (bitDepth.ExponentBits == 5 && bitDepth.BitsPerSample == 16))
            && this.alphaBitDepth == bitDepth;

        this.effort = this.fastLossless || encoder.Effort != 1 ? encoder.Effort : 2;
        bool hasBlackChannel = false;

        foreach (JxlExtraChannelMetadata channel in this.extraChannels)
        {
            this.narrowSamples &= channel.BitDepth.ExponentBits == 0 && channel.BitDepth.BitsPerSample <= narrowBits;
            hasBlackChannel |= channel.Type == JxlExtraChannelType.Black;
        }

        this.requiresLevelTen = !this.narrowSamples || hasBlackChannel || extraCount > 4
            || size.Width > (1 << 18) || size.Height > (1 << 18) || (long)size.Width * size.Height > (1L << 28);

        ColorProfileConverter? profileConverter = null;

        if (this.usesXyb)
        {
            // Coding XYB consumes working sRGB. Its retained ICC profile describes suggested output only.
            this.profile = this.colorType == JxlColorType.Luminance
                ? IccProfile.GetCompatibleProfileForEncoding(sourceProfile, PixelColorType.Luminance) : sourceProfile;
        }
        else if (this.colorType == JxlColorType.Other)
        {
            // Other has no compact encoding. Its ICC profile defines the encoded device components.
            this.profile = sourceProfile;
            profileConverter = IccProfile.CreateEncodingConverter(this.profile!, configuration.MemoryAllocator);
        }
        else
        {
            PixelColorType sampleColorType = this.hasBlack
                ? PixelColorType.CMYK : this.colorType == JxlColorType.Luminance ? PixelColorType.Luminance : PixelColorType.RGB;

            this.profile = IccProfile.GetCompatibleProfileForEncoding(
                sourceProfile, sampleColorType, configuration.MemoryAllocator, out profileConverter);
        }

        this.profileConverter = profileConverter;
        this.profileData = this.profile?.GetData() ?? ReadOnlyMemory<byte>.Empty;

        // The Level 10 bound applies to the original ICC bytes, independently of their entropy-coded size.
        // Check it before preparing a profile transform or renting encoder workspace.
        if (this.profileData.Length > (1 << 28))
        {
            throw new ImageFormatException("The ICC profile exceeds the JPEG XL limit of 268435456 bytes.");
        }

        _ = this.profileConverter?.GetIccTransform();
        this.requiresLevelTen |= this.profileData.Length > (1 << 22);

        // ICC data owns its color description. Otherwise retain explicit JPEG XL fields before shared CICP.
        // CICP matrix and range describe YUV storage, not the original RGB samples written by this encoder.
        // An implicit lossless replacement of coding XYB writes the decoded working-sRGB pixels.
        // Its suggested original encoding can have a different transfer curve; restoring that curve
        // would requantize the already packed source pixels instead of preserving their exact codes.
        CicpProfile? cicp = useWorkingRgb ? null : image.Metadata.CicpProfile;
        if (cicp?.Validate() != true)
        {
            cicp = null;
        }

        CicpTransferCharacteristics transfer = cicp?.TransferCharacteristics ?? CicpTransferCharacteristics.Iec61966_2_1;
        bool compatibleCicp = metadata.Gamma.HasValue || metadata.TransferCharacteristics.HasValue
            || (byte)transfer is 1 or 4 or 5 or 6 or 8 or 13 or 14 or 15 or 16 or 17 or 18;

        RgbPrimariesChromaticityCoordinates srgbPrimaries = KnownRgbWorkingSpaces.SRgb.ChromaticityCoordinates;
        ColorNumerics.GetCicpChromaticityCoordinates(
            compatibleCicp ? cicp?.ColorPrimaries ?? CicpColorPrimaries.Unspecified : CicpColorPrimaries.Unspecified,
            out CieXyChromaticityCoordinates cicpWhitePoint,
            out RgbPrimariesChromaticityCoordinates cicpPrimaries);

        CieXyChromaticityCoordinates whitePoint = useWorkingRgb ? KnownIlluminants.D65Chromaticity : metadata.WhitePoint ?? cicpWhitePoint;
        RgbPrimariesChromaticityCoordinates primaries = useWorkingRgb || this.colorType == JxlColorType.Luminance
            ? srgbPrimaries : metadata.Primaries ?? cicpPrimaries;

        // Named coordinates have exact format constants. Custom coordinates use signed millionths.
        this.whitePoint = whitePoint == KnownIlluminants.D65Chromaticity || whitePoint == KnownIlluminants.EChromaticity
            || whitePoint == KnownIlluminants.DciP3Chromaticity ? whitePoint : QuantizeChromaticity(whitePoint);

        this.primaries = primaries.Equals(srgbPrimaries) || primaries.Equals(KnownRgbWorkingSpaces.Rec2020.ChromaticityCoordinates)
            || primaries.Equals(KnownRgbWorkingSpaces.DisplayP3.ChromaticityCoordinates) ? primaries
            : new(QuantizeChromaticity(primaries.R), QuantizeChromaticity(primaries.G), QuantizeChromaticity(primaries.B));

        this.transferCharacteristics = useWorkingRgb ? CicpTransferCharacteristics.Iec61966_2_1 : metadata.TransferCharacteristics ?? (byte)transfer switch
        {
            1 or 6 or 14 or 15 => CicpTransferCharacteristics.ItuRBt709_6,
            8 or 13 or 16 or 17 or 18 => transfer,
            _ => CicpTransferCharacteristics.Iec61966_2_1
        };

        this.gamma = useWorkingRgb ? null : metadata.Gamma is Rational gamma ? (uint)Math.Round(gamma.ToDouble() * 10_000_000D)
            : metadata.TransferCharacteristics is null && (byte)transfer is 4 or 5
                ? (uint)Math.Round(10_000_000D * 5D / ((byte)transfer == 4 ? 11D : 14D)) : null;

        this.renderingIntent = useWorkingRgb ? IccRenderingIntent.MediaRelativeColorimetric
            : metadata.RenderingIntent ?? IccRenderingIntent.MediaRelativeColorimetric;

        float defaultIntensity = this.gamma.HasValue ? 255F
            : this.transferCharacteristics == CicpTransferCharacteristics.SmpteSt2084 ? 10000F
            : this.transferCharacteristics == CicpTransferCharacteristics.AribStdB67 ? 1000F : 255F;

        this.intensityTarget = HalfTypeHelper.Unpack(HalfTypeHelper.Pack(useWorkingRgb ? defaultIntensity : metadata.IntensityTarget ?? defaultIntensity));
        XybTransform iso = KnownXybTransforms.Iso18181;
        this.xybTransform = new(iso.Forward, iso.Inverse, iso.Biases, this.intensityTarget);
        RgbWorkingSpace targetWorkingSpace = this.usesXyb || this.profile is not null ? KnownRgbWorkingSpaces.SRgb
            : JxlColorConverterBase.GetWorkingSpace(
                this.whitePoint,
                this.primaries,
                this.transferCharacteristics,
                this.gamma is uint g ? new Rational(g, 10_000_000) : null,
                this.intensityTarget,
                this.usesXyb);

        this.colorConverter = JxlColorConverterBase.CreateForEncoding(
            this.colorType, this.usesXyb, this.xybTransform, this.hasBlack, targetWorkingSpace);

        // The full image frame sets the layout and the section count that size the retained section lengths. A cropped animation
        // frame has at most as many sections.
        this.SetFrameBounds(new Rectangle(Point.Empty, size));

        // As in libjxl, the cleared colors of the invisible samples of an image with unassociated alpha get the mean color of
        // their neighbors. That makes the frame smaller.
        this.smoothsInvisible = encoder.TransparentColorMode == TransparentColorMode.Clear && hasAlpha && !this.alphaAssociated
            && (this.suppliedAlphaIndex >= 0 || image.PixelType.AlphaRepresentation == PixelAlphaRepresentation.Unassociated);

        // Modular and VarDCT frames convert the image row by row into whole-image planes, so their scratch rows span the image width.
        // The fast lossless mode converts each coding group.
        this.groupWidth = this.fastLossless ? Math.Min(size.Width, GroupDimension) : size.Width;
        this.groupHeight = this.fastLossless ? Math.Min(size.Height, GroupDimension) : 1;

        this.configuration = configuration;
        MemoryAllocator allocator = configuration.MemoryAllocator;

        // The frame must retain its encoded bytes until section lengths are known. Use its declared sample
        // storage as a chunk-size hint, capped before multiplication and by the allocator's segment capacity.
        // This reduces small-chunk rentals without preallocating the complete uncompressed frame.
        int capacity = allocator.GetBufferCapacityInBytes();
        long pixels = Math.Min((long)size.Width * size.Height, capacity);
        int chunkSize = (int)Math.Min(pixels * this.componentCount * ((bitDepth.BitsPerSample + 7) / 8), capacity);
        this.payload = new ChunkedMemoryStream(allocator, chunkSize);
        Buffer2D<int>? samples = null;
        IMemoryOwner<Vector4>? pixelRow = null;
        IMemoryOwner<float>? floatRows = null;
        Buffer2D<float>? expandedAlpha = null;
        JxlUpsampler? alphaUpsampler = null;
        JxlVarDctEncoder? varDct = null;
        IMemoryOwner<int>? groupOrder = null;
        this.memoryAllocator = allocator;
        this.entropyScratch = new EntropyScratch(allocator);
        this.treeLearner = new JxlModularTreeLearner(allocator);

        try
        {
            // A fast lossless frame converts each component into a group plane, and it has no supplied channels. Other frames convert
            // straight into their own planes and channels. They need only one carrier row, which holds the quantized supplied alpha
            // before its reconstruction.
            int samplePlanes = this.fastLossless ? this.componentCount : this.suppliedAlphaIndex >= 0 ? 1 : 0;

            if (samplePlanes != 0)
            {
                samples = allocator.Allocate2D<int>(this.groupWidth, this.groupHeight * samplePlanes);
                this.sampleRegion = samples.GetRegion();
            }

            pixelRow = allocator.Allocate<Vector4>(this.groupWidth);

            // RGB and alpha rows, optional black, and non-overlapping ICC scratch share one reusable owner.
            floatRows = allocator.Allocate<float>(
                this.groupWidth * (this.hasBlack ? 12 : this.profileConverter is null ? 4 : 7));

            if (this.suppliedAlphaIndex >= 0 && this.extraChannels[this.suppliedAlphaIndex].DimensionShift != 0
                && (this.alphaAssociated || encoder.TransparentColorMode == TransparentColorMode.Clear))
            {
                // Associated colors and transparent-color removal use the alpha seen by the decoder.
                // Retain one expanded plane across frames; the supplied reduced samples remain caller-owned.
                expandedAlpha = allocator.Allocate2D<float>(size.Width, size.Height);
                int factor = 1 << this.extraChannels[this.suppliedAlphaIndex].DimensionShift;
                Size sourceSize = new(((size.Width - 1) / factor) + 1, ((size.Height - 1) / factor) + 1);
                alphaUpsampler = new(
                    ReadOnlyMemory<float>.Empty,
                    ReadOnlyMemory<float>.Empty,
                    ReadOnlyMemory<float>.Empty,
                    size,
                    sourceSize,
                    factor,
                    allocator);
            }

            if (this.usesXyb)
            {
                varDct = this.CreateVarDct(size);
            }

            // As cjxl does with its progressive option, every progressive frame writes its groups center first. A cropped animation
            // frame has at most as many groups as the full frame.
            if (encoder.Progressive)
            {
                groupOrder = allocator.Allocate<int>(this.layout.GroupCount);
            }

            // Sections with no selected samples emit no header. Clean lengths keep those TOC entries at zero.
            this.sectionSizes = allocator.Allocate<uint>(this.sectionCount, AllocationOptions.Clean);
        }
        catch
        {
            groupOrder?.Dispose();
            varDct?.Dispose();
            alphaUpsampler?.Dispose();
            expandedAlpha?.Dispose();

            // The core owns its buffers only after construction succeeds. A failed rent returns the local owners.
            floatRows?.Dispose();
            pixelRow?.Dispose();
            samples?.Dispose();
            this.payload.Dispose();
            throw;
        }

        this.samples = samples;
        this.pixelRow = pixelRow;
        this.floatRows = floatRows;
        this.expandedAlpha = expandedAlpha;
        this.alphaUpsampler = alphaUpsampler;
        this.varDct = varDct;
        this.groupOrder = groupOrder;
    }

    /// <summary>
    /// Gets the group of each group section of a pass of the current frame, in the order of the frame data, or empty for the natural
    /// order.
    /// </summary>
    private ReadOnlySpan<int> GroupOrder => this.groupOrder is null ? [] : this.groupOrder.Memory.Span[..this.layout.GroupCount];

    /// <summary>
    /// Gets a value indicating whether libjxl encodes a frame in its streaming mode with its default buffering setting.
    /// </summary>
    /// <param name="effort">The encoder effort from 1 to 10.</param>
    /// <param name="distance">The perceptual distance, or 0 for lossless coding.</param>
    /// <param name="progressive">Whether the frame is progressive: progressive AC passes, or a progressive lossless frame.</param>
    /// <param name="resampling">The factor by which the decoder upsamples the frame.</param>
    /// <param name="groupCount">The number of groups of the frame.</param>
    /// <returns><see langword="true"/> when libjxl uses the streaming mode.</returns>
    /// <remarks>
    /// <para>
    /// libjxl keeps the whole frame for effort 10, for efforts 8 and 9 at a distance of more than 0.5, and for effort 7 at a distance
    /// of 3 or more. It also keeps the whole frame when the frame has at most 8 groups, when it is progressive, or when it is
    /// resampled. Otherwise it encodes the frame in its streaming mode. That mode has no patch search and no butteraugli search.
    /// </para>
    /// <para>
    /// libjxl also keeps the whole frame for LF frames and a lossy palette. The encoder does not write those features.
    /// </para>
    /// </remarks>
    private static bool UsesStreamingEncoding(int effort, float distance, bool progressive, int resampling, int groupCount)
    {
        if (effort == 10 || (effort >= 8 && distance > .5F) || (effort == 7 && distance >= 3F))
        {
            return false;
        }

        return groupCount > 8 && !progressive && resampling == 1;
    }

    /// <summary>
    /// Sets the area of the next frame on the image canvas, its group layout, its streaming mode, its section count and its group order.
    /// </summary>
    /// <param name="bounds">The area of the image canvas that the frame covers.</param>
    /// <remarks>
    /// libjxl selects these values by the frame size, so a cropped animation frame can get another layout than the image.
    /// A modular frame selects its group size by the frame size. VarDCT and fast lossless frames use 256 pixels. The groups of a
    /// resampled frame cover the coded frame.
    /// </remarks>
    private void SetFrameBounds(Rectangle bounds)
    {
        Size size = bounds.Size;
        bool modularFrame = !this.usesXyb && !this.fastLossless;
        Size codedSize = new(((size.Width - 1) / this.resampling) + 1, ((size.Height - 1) / this.resampling) + 1);
        this.frameBounds = bounds;
        this.layout = new FrameLayout(codedSize, modularFrame ? FrameLayout.GetModularGroupSizeShift(size) : 1);
        this.streaming = UsesStreamingEncoding(this.effort, this.distance, this.encoder.Progressive, this.resampling, this.layout.GroupCount);

        // A progressive VarDCT frame has three passes, a progressive modular frame two.
        this.sectionCount = this.layout.GetSectionCount(this.encoder.Progressive ? this.usesXyb ? 3 : 2 : 1);

        // The constructor sets the first bounds before it allocates the order. Each frame sets its bounds again before it is written.
        if (this.groupOrder is not null)
        {
            GetCenterFirstOrder(this.layout, this.groupOrder.Memory.Span[..this.layout.GroupCount], this.memoryAllocator);
        }
    }

    /// <summary>
    /// Gets the center-first order of the coding groups of a frame, as libjxl sorts them for a progressive frame.
    /// </summary>
    /// <param name="layout">The group layout of the frame.</param>
    /// <param name="order">The destination with one entry for each group. Entry k receives the group of the k-th section of each pass.</param>
    /// <param name="allocator">The allocator of the sort keys.</param>
    /// <remarks>
    /// The groups go in concentric squares around the group that holds the frame center, in clockwise order. Each square starts on the
    /// side of the center group that is nearest to the frame center. The square of a group is its largest axis distance to the center
    /// group, so the order shows the center of the frame first.
    /// </remarks>
    private static void GetCenterFirstOrder(in FrameLayout layout, Span<int> order, MemoryAllocator allocator)
    {
        // The frame center, and the center of the group that holds it.
        long dimension = layout.GroupDimension;
        long imageX = layout.Size.Width / 2;
        long imageY = layout.Size.Height / 2;
        long centerX = (imageX / dimension * dimension) + (dimension / 2);
        long centerY = (imageY / dimension * dimension) + (dimension / 2);

        // The side of the center group that is nearest to the frame center: 0 left, 1 bottom, 2 right, 3 top. The angle of each group
        // turns by a quarter for each side, so the squares start on that side. The double arithmetic keeps the rounding of the
        // reference, because a diagonal group can be at the wrap of the remainder.
        double direction = -Math.Atan2(imageY - centerY, imageX - centerX);
        long side = (long)(((direction + (5 * Math.PI / 4)) % (2 * Math.PI)) * 2 / Math.PI);
        double start = side * (Math.PI / 2);

        using IMemoryOwner<GroupKey> keyOwner = allocator.Allocate<GroupKey>(order.Length);
        Span<GroupKey> keys = keyOwner.Memory.Span[..order.Length];
        for (int group = 0; group < keys.Length; group++)
        {
            long dx = ((group % layout.GroupColumns) * dimension) + (dimension / 2) - centerX;
            long dy = ((group / layout.GroupColumns) * dimension) + (dimension / 2) - centerY;
            double angle = Math.IEEERemainder(Math.Atan2(dy, dx) + (Math.PI / 4) + start, 2 * Math.PI);
            keys[group] = new GroupKey(Math.Max(Math.Abs(dx), Math.Abs(dy)), angle, group);
        }

        // Two groups have the same square and the same angle only when they are the same group, so the sort order is unique.
        keys.Sort();
        for (int i = 0; i < keys.Length; i++)
        {
            order[i] = keys[i].Group;
        }
    }

    /// <summary>
    /// Creates the VarDCT workspace of a lossy frame with the streaming mode of the current frame.
    /// </summary>
    /// <param name="size">The frame size before resampling.</param>
    /// <returns>The workspace. The caller owns it.</returns>
    /// <remarks>
    /// The VarDCT frame keeps the whole-frame XYB planes and the quantized frame data until all sections are written.
    /// </remarks>
    private JxlVarDctEncoder CreateVarDct(Size size)
    {
        // As in libjxl, the butteraugli search maps the value one to 80 nits, or to the intensity target for PQ and HLG.
        // The test reads the transfer function of the image header. The header signals PQ or HLG only when it has no ICC
        // profile and no gamma. The encoder writes the profile or the gamma in place of the transfer function.
        bool headerSignalsPqOrHlg = this.profile is null && this.gamma is null
            && this.transferCharacteristics is CicpTransferCharacteristics.SmpteSt2084 or CicpTransferCharacteristics.AribStdB67;

        float butteraugliIntensity = headerSignalsPqOrHlg ? this.intensityTarget : 80F;

        // A resampled frame uses a quarter of the distance plus 0.25. That gives about the same bits per pixel as the image
        // distance at full size.
        float frameDistance = this.resampling == 1 ? this.distance : (this.distance * .25F) + .25F;

        // cjxl turns patches off with its progressive option. With patches, the decoder requires that every extra channel has the
        // upsampling of the color. A resampled extra channel with a dimension shift of 2 or more has a larger upsampling.
        bool allowsPatches = !this.encoder.Progressive;
        foreach (JxlExtraChannelMetadata channel in this.extraChannels)
        {
            allowsPatches &= this.resampling == 1 || channel.DimensionShift <= 1;
        }

        // A progressive frame reads its DC from an LF frame, as with the progressive DC of cjxl. libjxl writes no LF frame for an image
        // with extra channels or for a resampled frame. An LF frame has no crop fields and always covers the image, so a cropped
        // animation frame codes its own DC. The LF frame has one sample for each block.
        bool usesLfFrame = this.encoder.Progressive && this.extraChannels.Length == 0 && this.resampling == 1 && size == this.size;
        Size blocks = new(((size.Width - 1) / 8) + 1, ((size.Height - 1) / 8) + 1);

        return new JxlVarDctEncoder(
            this.memoryAllocator,
            size,
            this.resampling,
            frameDistance,
            this.distance,
            this.effort,
            this.bitDepth.BitsPerSample,
            this.extraChannels.Length,
            this.streaming,
            allowsPatches,
            usesLfFrame,
            FrameLayout.GetModularGroupSizeShift(blocks),
            this.smoothsInvisible,
            this.xybTransform,
            new JxlButteraugliParameters(1F, 1F, butteraugliIntensity));
    }

    /// <summary>
    /// Resolves the image settings and encodes its samples without changing source pixels or format settings.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel type.</typeparam>
    /// <param name="image">The source image.</param>
    /// <param name="cancellationToken">The token checked before groups and rows.</param>
    public void Encode<TPixel>(Image<TPixel> image, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        cancellationToken.ThrowIfCancellationRequested();
        this.PrepareAnimation(image);
        this.WriteContainerHeader(image.Metadata);

        if (this.usesXyb)
        {
            this.EncodeAlpha<TPixel, JxlSampleConverter.Binary32Operator, EmptyState>(image, default, cancellationToken);
            return;
        }

        JxlBitDepth bitDepth = this.bitDepth;

        if (bitDepth.ExponentBits == 0 && bitDepth.BitsPerSample < 23)
        {
            this.EncodeAlpha<TPixel, JxlSampleConverter.IntegerEncodingOperator, JxlSampleConverter.IntegerEncodingOperator>(
                image,
                new JxlSampleConverter.IntegerEncodingOperator(bitDepth.BitsPerSample),
                cancellationToken);
        }
        else if (bitDepth.ExponentBits == 0)
        {
            this.EncodeAlpha<TPixel, JxlSampleConverter.AccurateIntegerEncodingOperator, JxlSampleConverter.AccurateIntegerEncodingOperator>(
                image,
                new JxlSampleConverter.AccurateIntegerEncodingOperator(bitDepth.BitsPerSample),
                cancellationToken);
        }
        else if (bitDepth.BitsPerSample == 32)
        {
            this.EncodeAlpha<TPixel, JxlSampleConverter.Binary32Operator, EmptyState>(image, default, cancellationToken);
        }
        else if (bitDepth.BitsPerSample == 16 && bitDepth.ExponentBits == 5)
        {
            this.EncodeAlpha<TPixel, JxlSampleConverter.HalfEncodingOperator, EmptyState>(image, default, cancellationToken);
        }
        else if (bitDepth.ExponentBits == 8)
        {
            this.EncodeAlpha<TPixel, JxlSampleConverter.Exponent8EncodingOperator, JxlSampleConverter.Exponent8EncodingOperator>(
                image,
                new JxlSampleConverter.Exponent8EncodingOperator(bitDepth.BitsPerSample),
                cancellationToken);
        }
        else
        {
            this.EncodeAlpha<TPixel, JxlSampleConverter.CustomFloatEncodingOperator, JxlSampleConverter.CustomFloatEncodingOperator>(
                image,
                new JxlSampleConverter.CustomFloatEncodingOperator(bitDepth),
                cancellationToken);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        this.varDct?.Dispose();
        this.alphaUpsampler?.Dispose();
        this.expandedAlpha?.Dispose();
        this.sectionSizes.Dispose();
        this.groupOrder?.Dispose();
        this.floatRows.Dispose();
        this.pixelRow.Dispose();
        this.samples?.Dispose();
        this.payload.Dispose();
        this.codestream?.Dispose();
        this.entropyScratch.Dispose();
        this.treeLearner.Dispose();
        this.localTree?.Dispose();
    }

    /// <summary>
    /// Converts the frame metadata fractions to the clock shared by all JPEG XL frames.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel type.</typeparam>
    /// <param name="image">The complete coalesced source sequence.</param>
    private void PrepareAnimation<TPixel>(Image<TPixel> image)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        this.animated = image.Frames.Count > 1;

        if (!this.animated)
        {
            return;
        }

        // The header stores the rate in ticks per second. Its numerator can reach 2^30 and its denominator can reach 1024.
        // The encoder uses one rate for all frames and leaves the source delays unchanged.
        const ulong maximumRateNumerator = 1UL << 30;
        const uint maximumRateDenominator = 1024;
        ulong numerator = 1;
        ulong longestNumerator = 0;
        ulong longestDenominator = 1;
        bool zeroDelay = false;

        foreach (ImageFrame<TPixel> frame in image.Frames)
        {
            LongRational delay = frame.Metadata.GetJxlMetadata().GetDisplayDuration().Simplify();

            // Equivalent positive fractions can have two negative components. Widen before taking
            // their magnitudes so long.MinValue remains representable, without changing source metadata.
            ulong durationNumerator = (ulong)Int128.Abs(delay.Numerator);
            ulong denominator = (ulong)Int128.Abs(delay.Denominator);

            // A common multiple of the denominators gives whole ticks for each delay.
            // The product can exceed 64 bits. The header limit can force a lower rate.
            UInt128 multiple = (UInt128)numerator * (denominator / Numerics.GreatestCommonDivisor(numerator, denominator));
            numerator = (ulong)UInt128.Min(multiple, maximumRateNumerator);
            zeroDelay |= durationNumerator == 0;

            if ((UInt128)durationNumerator * longestDenominator > (UInt128)longestNumerator * denominator)
            {
                longestNumerator = durationNumerator;
                longestDenominator = denominator;
            }
        }

        if (longestNumerator != 0)
        {
            // Each duration must fit in a uint. The largest permitted denominator gives the lowest rate for this numerator.
            // If the longest delay still needs too many ticks, the encoder must reduce the numerator.
            UInt128 limit = (UInt128)uint.MaxValue * maximumRateDenominator * longestDenominator / longestNumerator;
            numerator = Math.Max(1UL, (ulong)UInt128.Min(numerator, limit));
        }

        ulong common = 0;

        foreach (ImageFrame<TPixel> frame in image.Frames)
        {
            LongRational delay = frame.Metadata.GetJxlMetadata().GetDisplayDuration();
            ulong durationNumerator = (ulong)Int128.Abs(delay.Numerator);
            ulong durationDenominator = (ulong)Int128.Abs(delay.Denominator);
            ulong duration = (ulong)((UInt128)durationNumerator * numerator / durationDenominator);
            common = Numerics.GreatestCommonDivisor(common, duration);
        }

        ulong maximum = (ulong)((UInt128)longestNumerator * numerator / longestDenominator);
        ulong required = maximum == 0 ? 1 : ((maximum - 1) / uint.MaxValue) + 1;
        uint selected = (uint)Math.Min(required, maximumRateDenominator);

        // The integer division in the previous loop discards fractions of a tick.
        // Select the smallest permitted divisor that preserves all whole tick counts.
        // If none fits, keep the denominator that limits the longest frame.
        for (uint candidate = selected; common != 0 && candidate <= maximumRateDenominator; candidate++)
        {
            if (common % candidate == 0)
            {
                selected = candidate;
                break;
            }
        }

        if (zeroDelay)
        {
            // A zero tick count hides a non-final frame. Increase the rate within the
            // header limits so one tick adds as little display time as possible.
            ulong maximumTicks = maximum / selected;
            ulong factor = maximumRateNumerator / numerator;

            if (maximumTicks != 0)
            {
                // If the longest duration already exceeds the limit, integer division gives zero.
                // A factor of one preserves the rate for the other frames.
                factor = Math.Min(factor, Math.Max(1UL, uint.MaxValue / maximumTicks));
            }

            numerator *= factor;
        }

        this.ticksPerSecondNumerator = (uint)numerator;
        this.ticksPerSecondDenominator = selected;

        for (int i = 0; i < image.Frames.Count; i++)
        {
            uint duration = this.GetFrameDuration(image.Frames[i].Metadata.GetJxlMetadata().GetDisplayDuration(), i == image.Frames.Count - 1);

            // Level 5 permits displayed frames at no more than 120 fps. The encoded clock and duration,
            // including the one tick used for a displayed zero-delay source frame, determine that rate.
            this.requiresLevelTen |= duration > 0 && (UInt128)duration * selected * 120 < numerator;
        }
    }

    /// <summary>
    /// Expresses one source delay in the prepared file clock, retaining non-final frames as displayed frames.
    /// </summary>
    /// <param name="delay">The finite, nonnegative delay supplied by frame metadata, in seconds.</param>
    /// <param name="last">Whether this is the final displayed frame.</param>
    /// <returns>The serialized unsigned tick count.</returns>
    private uint GetFrameDuration(LongRational delay, bool last)
    {
        // Metadata supplies a nonnegative duration. Component magnitudes retain signed equivalents
        // and long.MinValue components without changing the source fraction.
        ulong numerator = (ulong)Int128.Abs(delay.Numerator);
        ulong denominator = (ulong)Int128.Abs(delay.Denominator);
        UInt128 ticks = (UInt128)numerator * this.ticksPerSecondNumerator
            / ((UInt128)denominator * this.ticksPerSecondDenominator);

        uint duration = (uint)UInt128.Min(ticks, uint.MaxValue);

        // A non-final zero duration denotes a hidden reference frame. Source image frames are displayed.
        return !last && duration == 0 ? 1U : duration;
    }

    /// <summary>
    /// Writes the container signature, the file type box and the level box when the output needs the container. Then sends the
    /// codestream to the retained codestream stream, so that each codestream box gets its exact size.
    /// </summary>
    /// <param name="metadata">The source image metadata, borrowed without changes.</param>
    /// <remarks>
    /// libjxl uses the container when the image has metadata boxes, a frame index or needs Level 10. It writes the codestream headers in a first
    /// partial codestream box before the metadata boxes. It writes each frame in a partial codestream box, or the whole codestream
    /// in one complete codestream box when no partial box comes before the last frame. Each box has its size.
    /// </remarks>
    private void WriteContainerHeader(Metadata.ImageMetadata metadata)
    {
        byte[]? exif = this.encoder.SkipMetadata ? null : metadata.ExifProfile?.GetDataForEncoding();
        byte[]? xmp = this.encoder.SkipMetadata ? null : metadata.XmpProfile?.GetDataForEncoding();

        // The frame index is a box, so it also needs the container.
        if (exif is null && xmp is null && !this.requiresLevelTen && !this.encoder.WriteFrameIndex)
        {
            return;
        }

        this.outputStream.Write(JxlConstants.ContainerSignature);

        // The ftyp box has 20 bytes. The repository has no 20-element inline array, so the box uses 20 of the 24 bytes.
        InlineArray24<byte> storage = default;
        Span<byte> header = storage;
        BinaryPrimitives.WriteUInt32BigEndian(header, 20);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], JxlConstants.FileTypeBox);
        BinaryPrimitives.WriteUInt32BigEndian(header[8..], JxlConstants.MajorBrand);
        BinaryPrimitives.WriteUInt32BigEndian(header[12..], 0);
        BinaryPrimitives.WriteUInt32BigEndian(header[16..], JxlConstants.MajorBrand);
        this.outputStream.Write(header[..20]);

        if (this.requiresLevelTen)
        {
            // The level box follows ftyp and contains exactly one level byte. A raw codestream has no
            // level declaration, so Level 10 output needs the container even when metadata is omitted.
            BinaryPrimitives.WriteUInt32BigEndian(header, 9);
            BinaryPrimitives.WriteUInt32BigEndian(header[4..], JxlConstants.LevelBox);
            header[8] = 10;
            this.outputStream.Write(header[..9]);
        }

        this.exifData = exif;
        this.xmpPayload = xmp;
        this.containerStream = this.outputStream;
        this.codestream = new ChunkedMemoryStream(this.memoryAllocator);
        this.outputStream = this.codestream;
    }

    /// <summary>
    /// Writes the retained codestream bytes and the bytes that follow them in one codestream box.
    /// </summary>
    /// <param name="container">The caller's stream.</param>
    /// <param name="followingLength">The number of codestream bytes that the caller writes after this method returns.</param>
    /// <param name="last">Whether the box holds the end of the codestream.</param>
    /// <param name="cancellationToken">The token checked during the transfer.</param>
    private void WriteCodestreamBox(Stream container, long followingLength, bool last, CancellationToken cancellationToken)
    {
        ChunkedMemoryStream codestream = this.codestream!;
        long retained = codestream.Position;

        // The last box is a complete codestream box when no partial box comes before it. A partial box starts with its 4-byte index.
        // The high bit of the index marks the last partial box.
        bool complete = last && this.partialCodestreamCount == 0;
        long contentLength = retained + followingLength + (complete ? 0 : 4);
        this.codestreamLength += retained + followingLength;

        // The longest header has a 16-byte box header and a 4-byte partial index. It fits in the 24-byte inline array.
        InlineArray24<byte> storage = default;
        Span<byte> header = storage;
        int headerLength;
        if (contentLength + 8 <= uint.MaxValue)
        {
            BinaryPrimitives.WriteUInt32BigEndian(header, (uint)(contentLength + 8));
            BinaryPrimitives.WriteUInt32BigEndian(header[4..], complete ? JxlConstants.CompleteCodestreamBox : JxlConstants.PartialCodestreamBox);
            headerLength = 8;
        }
        else
        {
            // A box of 2^32 bytes or more has the size 1 and the 64-bit size after its type.
            BinaryPrimitives.WriteUInt32BigEndian(header, 1);
            BinaryPrimitives.WriteUInt32BigEndian(header[4..], complete ? JxlConstants.CompleteCodestreamBox : JxlConstants.PartialCodestreamBox);
            BinaryPrimitives.WriteUInt64BigEndian(header[8..], (ulong)(contentLength + 16));
            headerLength = 16;
        }

        if (!complete)
        {
            BinaryPrimitives.WriteUInt32BigEndian(header[headerLength..], this.partialCodestreamCount++ | (last ? 0x80000000U : 0U));
            headerLength += 4;
        }

        container.Write(header[..headerLength]);
        codestream.WriteTo(container, retained, cancellationToken);
        codestream.Position = 0;
    }

    /// <summary>
    /// Writes one metadata box as a Brotli-compressed box, as libjxl writes metadata boxes by default.
    /// </summary>
    /// <param name="container">The caller's stream.</param>
    /// <param name="type">The type of the metadata box.</param>
    /// <param name="zeroCount">The number of zero bytes, at most 4, that start the box content before the data.</param>
    /// <param name="data">The data of the box content, or <see langword="null"/> when the image has no such metadata.</param>
    /// <remarks>
    /// The Brotli box holds the original box type, then the Brotli stream of the content. libjxl compresses at quality 4 with the
    /// default window of 22 bits.
    /// </remarks>
    private void WriteCompressedMetadataBox(Stream container, uint type, int zeroCount, byte[]? data)
    {
        if (data is null)
        {
            return;
        }

        int contentLength = zeroCount + data.Length;
        using IMemoryOwner<byte> compressedOwner = this.memoryAllocator.Allocate<byte>(BrotliEncoder.GetMaxCompressedLength(contentLength));
        Span<byte> compressed = compressedOwner.Memory.Span;

        // One Brotli stream compresses the zero bytes, then the data, so the content needs no joined copy. The buffer has the maximum
        // compressed length of the content, so the final call completes the stream.
        using BrotliEncoder brotli = new(4, 22);
        ReadOnlySpan<byte> zeros = [0, 0, 0, 0];
        _ = brotli.Compress(zeros[..zeroCount], compressed, out _, out int zeroBytes, false);
        _ = brotli.Compress(data, compressed[zeroBytes..], out _, out int dataBytes, true);
        int compressedLength = zeroBytes + dataBytes;

        // An array length is at most int.MaxValue, and the compressed length is at most the maximum compressed length. Thus the box size
        // fits in the 32-bit size field.
        InlineArray12<byte> storage = default;
        Span<byte> header = storage;
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)compressedLength + 12U);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], JxlConstants.CompressedMetadataBox);
        BinaryPrimitives.WriteUInt32BigEndian(header[8..], type);
        container.Write(header);
        container.Write(compressed[..compressedLength]);
    }

    /// <summary>
    /// Rounds custom xy coordinates to the signed millionths stored in the compact color header.
    /// </summary>
    /// <param name="value">The source chromaticity, validated at its metadata boundary.</param>
    /// <returns>The exact float coordinates that the header reader will reconstruct.</returns>
    private static CieXyChromaticityCoordinates QuantizeChromaticity(CieXyChromaticityCoordinates value)
        => new(MathF.Round(value.X * 1_000_000F) * 1E-6F, MathF.Round(value.Y * 1_000_000F) * 1E-6F);

    /// <summary>
    /// Selects alpha packing once before the frame's group and row traversal.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel type.</typeparam>
    /// <typeparam name="TColor">The prepared color packing operation.</typeparam>
    /// <typeparam name="TColorState">The type of the prepared state of <typeparamref name="TColor"/>.</typeparam>
    /// <param name="image">The source frame.</param>
    /// <param name="colorState">The prepared state of the color operation.</param>
    /// <param name="cancellationToken">The token checked during encoding.</param>
    private void EncodeAlpha<TPixel, TColor, TColorState>(Image<TPixel> image, in TColorState colorState, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
        where TColor : struct, JxlSampleConverter.IConversionOperator<float, int, TColorState>
    {
        if (!this.hasAlpha || (!this.usesXyb && this.alphaBitDepth == this.bitDepth))
        {
            this.EncodeBlack<TPixel, TColor, TColorState, TColor, TColorState>(image, this.outputStream, in colorState, in colorState, cancellationToken);
            return;
        }

        JxlBitDepth bitDepth = this.alphaBitDepth;

        if (bitDepth.ExponentBits == 0 && bitDepth.BitsPerSample < 23)
        {
            this.EncodeBlack<TPixel, TColor, TColorState, JxlSampleConverter.IntegerEncodingOperator, JxlSampleConverter.IntegerEncodingOperator>(
                image,
                this.outputStream,
                in colorState,
                new JxlSampleConverter.IntegerEncodingOperator(bitDepth.BitsPerSample),
                cancellationToken);
        }
        else if (bitDepth.ExponentBits == 0)
        {
            this.EncodeBlack<TPixel, TColor, TColorState, JxlSampleConverter.AccurateIntegerEncodingOperator,
                JxlSampleConverter.AccurateIntegerEncodingOperator>(
                image,
                this.outputStream,
                in colorState,
                new JxlSampleConverter.AccurateIntegerEncodingOperator(bitDepth.BitsPerSample),
                cancellationToken);
        }
        else if (bitDepth.BitsPerSample == 32)
        {
            this.EncodeBlack<TPixel, TColor, TColorState, JxlSampleConverter.Binary32Operator, EmptyState>(
                image,
                this.outputStream,
                in colorState,
                default,
                cancellationToken);
        }
        else if (bitDepth.BitsPerSample == 16 && bitDepth.ExponentBits == 5)
        {
            this.EncodeBlack<TPixel, TColor, TColorState, JxlSampleConverter.HalfEncodingOperator, EmptyState>(
                image,
                this.outputStream,
                in colorState,
                default,
                cancellationToken);
        }
        else if (bitDepth.ExponentBits == 8)
        {
            this.EncodeBlack<TPixel, TColor, TColorState, JxlSampleConverter.Exponent8EncodingOperator, JxlSampleConverter.Exponent8EncodingOperator>(
                image,
                this.outputStream,
                in colorState,
                new JxlSampleConverter.Exponent8EncodingOperator(bitDepth.BitsPerSample),
                cancellationToken);
        }
        else
        {
            this.EncodeBlack<TPixel, TColor, TColorState, JxlSampleConverter.CustomFloatEncodingOperator, JxlSampleConverter.CustomFloatEncodingOperator>(
                image,
                this.outputStream,
                in colorState,
                new JxlSampleConverter.CustomFloatEncodingOperator(bitDepth),
                cancellationToken);
        }
    }

    /// <summary>
    /// Selects the black component's representation before frame traversal.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel type.</typeparam>
    /// <typeparam name="TColor">The color conversion type.</typeparam>
    /// <typeparam name="TColorState">The type of the prepared state of <typeparamref name="TColor"/>.</typeparam>
    /// <typeparam name="TAlpha">The alpha conversion type.</typeparam>
    /// <typeparam name="TAlphaState">The type of the prepared state of <typeparamref name="TAlpha"/>.</typeparam>
    /// <param name="image">The complete source sequence.</param>
    /// <param name="stream">The borrowed destination stream.</param>
    /// <param name="colorState">The prepared state of the color conversion.</param>
    /// <param name="alphaState">The prepared state of the alpha conversion.</param>
    /// <param name="cancellationToken">The token checked during encoding.</param>
    private void EncodeBlack<TPixel, TColor, TColorState, TAlpha, TAlphaState>(
        Image<TPixel> image, Stream stream, in TColorState colorState, in TAlphaState alphaState, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
        where TColor : struct, JxlSampleConverter.IConversionOperator<float, int, TColorState>
        where TAlpha : struct, JxlSampleConverter.IConversionOperator<float, int, TAlphaState>
    {
        if (!this.hasBlack || this.blackBitDepth == this.bitDepth)
        {
            this.EncodeFrame<TPixel, TColor, TColorState, TAlpha, TAlphaState, TColor, TColorState>(
                image,
                stream,
                in colorState,
                in alphaState,
                in colorState,
                cancellationToken);
            return;
        }

        if (this.blackBitDepth == this.alphaBitDepth)
        {
            this.EncodeFrame<TPixel, TColor, TColorState, TAlpha, TAlphaState, TAlpha, TAlphaState>(
                image,
                stream,
                in colorState,
                in alphaState,
                in alphaState,
                cancellationToken);
            return;
        }

        JxlBitDepth bitDepth = this.blackBitDepth;

        if (bitDepth.ExponentBits == 0 && bitDepth.BitsPerSample < 23)
        {
            this.EncodeFrame<TPixel, TColor, TColorState, TAlpha, TAlphaState, JxlSampleConverter.IntegerEncodingOperator,
                JxlSampleConverter.IntegerEncodingOperator>(
                image,
                stream,
                in colorState,
                in alphaState,
                new JxlSampleConverter.IntegerEncodingOperator(bitDepth.BitsPerSample),
                cancellationToken);
        }
        else if (bitDepth.ExponentBits == 0)
        {
            this.EncodeFrame<TPixel, TColor, TColorState, TAlpha, TAlphaState, JxlSampleConverter.AccurateIntegerEncodingOperator,
                JxlSampleConverter.AccurateIntegerEncodingOperator>(
                image,
                stream,
                in colorState,
                in alphaState,
                new JxlSampleConverter.AccurateIntegerEncodingOperator(bitDepth.BitsPerSample),
                cancellationToken);
        }
        else if (bitDepth.BitsPerSample == 32)
        {
            this.EncodeFrame<TPixel, TColor, TColorState, TAlpha, TAlphaState, JxlSampleConverter.Binary32Operator, EmptyState>(
                image,
                stream,
                in colorState,
                in alphaState,
                default,
                cancellationToken);
        }
        else if (bitDepth.BitsPerSample == 16 && bitDepth.ExponentBits == 5)
        {
            this.EncodeFrame<TPixel, TColor, TColorState, TAlpha, TAlphaState, JxlSampleConverter.HalfEncodingOperator, EmptyState>(
                image,
                stream,
                in colorState,
                in alphaState,
                default,
                cancellationToken);
        }
        else if (bitDepth.ExponentBits == 8)
        {
            this.EncodeFrame<TPixel, TColor, TColorState, TAlpha, TAlphaState, JxlSampleConverter.Exponent8EncodingOperator,
                JxlSampleConverter.Exponent8EncodingOperator>(
                image,
                stream,
                in colorState,
                in alphaState,
                new JxlSampleConverter.Exponent8EncodingOperator(bitDepth.BitsPerSample),
                cancellationToken);
        }
        else
        {
            this.EncodeFrame<TPixel, TColor, TColorState, TAlpha, TAlphaState, JxlSampleConverter.CustomFloatEncodingOperator,
                JxlSampleConverter.CustomFloatEncodingOperator>(
                image,
                stream,
                in colorState,
                in alphaState,
                new JxlSampleConverter.CustomFloatEncodingOperator(bitDepth),
                cancellationToken);
        }
    }

    /// <summary>
    /// Selects primary-alpha reconstruction before traversing frames, groups or rows.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel type.</typeparam>
    /// <typeparam name="TColor">The prepared color packing operation.</typeparam>
    /// <typeparam name="TColorState">The type of the prepared state of <typeparamref name="TColor"/>.</typeparam>
    /// <typeparam name="TAlpha">The prepared alpha packing operation.</typeparam>
    /// <typeparam name="TAlphaState">The type of the prepared state of <typeparamref name="TAlpha"/>.</typeparam>
    /// <typeparam name="TBlack">The prepared black-component conversion.</typeparam>
    /// <typeparam name="TBlackState">The type of the prepared state of <typeparamref name="TBlack"/>.</typeparam>
    /// <param name="source">The source image and complete frame sequence.</param>
    /// <param name="stream">The destination stream.</param>
    /// <param name="colorState">The prepared state of the color packing operation selected before traversal.</param>
    /// <param name="alphaState">The prepared state of the alpha packing operation selected before traversal.</param>
    /// <param name="blackState">The prepared state of the black-component conversion selected before traversal.</param>
    /// <param name="cancellationToken">The token checked during conversion and emission.</param>
    private void EncodeFrame<TPixel, TColor, TColorState, TAlpha, TAlphaState, TBlack, TBlackState>(
        Image<TPixel> source,
        Stream stream,
        in TColorState colorState,
        in TAlphaState alphaState,
        in TBlackState blackState,
        CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
        where TColor : struct, JxlSampleConverter.IConversionOperator<float, int, TColorState>
        where TAlpha : struct, JxlSampleConverter.IConversionOperator<float, int, TAlphaState>
        where TBlack : struct, JxlSampleConverter.IConversionOperator<float, int, TBlackState>
    {
        JxlBitDepth depth = this.alphaBitDepth;

        if (this.suppliedAlphaIndex < 0 || (!this.alphaAssociated && this.encoder.TransparentColorMode != TransparentColorMode.Clear))
        {
            this.EncodeFrame<TPixel, TColor, TColorState, TAlpha, TAlphaState, TBlack, TBlackState, JxlSampleConverter.Binary32Operator, EmptyState>(
                source,
                stream,
                in colorState,
                in alphaState,
                in blackState,
                default,
                cancellationToken);
        }
        else if (depth.ExponentBits == 0 && this.bitDepth.BitsPerSample < 23)
        {
            this.EncodeFrame<TPixel, TColor, TColorState, TAlpha, TAlphaState, TBlack, TBlackState, JxlSampleConverter.IntegerOperator,
                JxlSampleConverter.IntegerOperator>(
                source,
                stream,
                in colorState,
                in alphaState,
                in blackState,
                new JxlSampleConverter.IntegerOperator(depth.BitsPerSample),
                cancellationToken);
        }
        else if (depth.ExponentBits == 0)
        {
            this.EncodeFrame<TPixel, TColor, TColorState, TAlpha, TAlphaState, TBlack, TBlackState, JxlSampleConverter.AccurateIntegerOperator,
                JxlSampleConverter.AccurateIntegerOperator>(
                source,
                stream,
                in colorState,
                in alphaState,
                in blackState,
                new JxlSampleConverter.AccurateIntegerOperator(depth.BitsPerSample),
                cancellationToken);
        }
        else if (depth.BitsPerSample == 32)
        {
            this.EncodeFrame<TPixel, TColor, TColorState, TAlpha, TAlphaState, TBlack, TBlackState, JxlSampleConverter.Binary32Operator, EmptyState>(
                source,
                stream,
                in colorState,
                in alphaState,
                in blackState,
                default,
                cancellationToken);
        }
        else if (depth.ExponentBits == 8)
        {
            this.EncodeFrame<TPixel, TColor, TColorState, TAlpha, TAlphaState, TBlack, TBlackState, JxlSampleConverter.Exponent8Operator,
                JxlSampleConverter.Exponent8Operator>(
                source,
                stream,
                in colorState,
                in alphaState,
                in blackState,
                new JxlSampleConverter.Exponent8Operator(depth.BitsPerSample),
                cancellationToken);
        }
        else
        {
            this.EncodeFrame<TPixel, TColor, TColorState, TAlpha, TAlphaState, TBlack, TBlackState, JxlSampleConverter.CustomFloatOperator,
                JxlSampleConverter.CustomFloatOperator>(
                source,
                stream,
                in colorState,
                in alphaState,
                in blackState,
                new JxlSampleConverter.CustomFloatOperator(depth),
                cancellationToken);
        }
    }

    /// <summary>
    /// Builds frame sections in retained workspace before writing their lengths and payload.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel type.</typeparam>
    /// <typeparam name="TColor">The prepared color packing operation.</typeparam>
    /// <typeparam name="TColorState">The type of the prepared state of <typeparamref name="TColor"/>.</typeparam>
    /// <typeparam name="TAlpha">The prepared alpha packing operation.</typeparam>
    /// <typeparam name="TAlphaState">The type of the prepared state of <typeparamref name="TAlpha"/>.</typeparam>
    /// <typeparam name="TBlack">The prepared black-component operation.</typeparam>
    /// <typeparam name="TBlackState">The type of the prepared state of <typeparamref name="TBlack"/>.</typeparam>
    /// <typeparam name="TAlphaDecode">The prepared reconstruction of primary alpha from stored carriers.</typeparam>
    /// <typeparam name="TAlphaDecodeState">The type of the prepared state of <typeparamref name="TAlphaDecode"/>.</typeparam>
    /// <param name="source">The source image and complete frame sequence.</param>
    /// <param name="stream">The destination stream.</param>
    /// <param name="colorState">The prepared state of the color operation.</param>
    /// <param name="alphaState">The prepared state of the alpha operation.</param>
    /// <param name="blackState">The prepared state of the packing operation for the profile-derived black component.</param>
    /// <param name="alphaDecodeState">The prepared state of the matching primary-alpha reconstruction.</param>
    /// <param name="cancellationToken">The token checked between groups, rows and output transfers.</param>
    private void EncodeFrame<TPixel, TColor, TColorState, TAlpha, TAlphaState, TBlack, TBlackState, TAlphaDecode, TAlphaDecodeState>(
        Image<TPixel> source,
        Stream stream,
        in TColorState colorState,
        in TAlphaState alphaState,
        in TBlackState blackState,
        in TAlphaDecodeState alphaDecodeState,
        CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
        where TColor : struct, JxlSampleConverter.IConversionOperator<float, int, TColorState>
        where TAlpha : struct, JxlSampleConverter.IConversionOperator<float, int, TAlphaState>
        where TBlack : struct, JxlSampleConverter.IConversionOperator<float, int, TBlackState>
        where TAlphaDecode : struct, JxlSampleConverter.IConversionOperator<int, float, TAlphaDecodeState>
    {
        Configuration configuration = source.Configuration;
        MemoryAllocator allocator = configuration.MemoryAllocator;

        // The output buffer holds at least one complete batch of the stream writer.
        using IMemoryOwner<byte> outputOwner = allocator.Allocate<byte>(Math.Max(SymbolBatchBytes, configuration.StreamProcessingBufferSize));
        Span<byte> output = outputOwner.Memory.Span;

        bool clearTransparent = this.suppliedAlphaIndex >= 0
            ? this.encoder.TransparentColorMode == TransparentColorMode.Clear
            : EncodingUtilities.ShouldReplaceTransparentPixels<TPixel>(this.encoder.TransparentColorMode);

        Span<Vector4> pixelRow = this.pixelRow.Memory.Span[..this.groupWidth];
        Span<float> floatRows = this.floatRows.Memory.Span;
        ChunkedMemoryStream payload = this.payload;
        this.WriteImageHeader(output);

        // libjxl writes the codestream headers in the first partial codestream box when metadata boxes follow them.
        if (this.containerStream is Stream metadataContainer && (this.exifData is not null || this.xmpPayload is not null))
        {
            // The EXIF box starts with the 4-byte offset of the TIFF header, which is zero here.
            this.WriteCodestreamBox(metadataContainer, 0, false, cancellationToken);
            this.WriteCompressedMetadataBox(metadataContainer, JxlConstants.ExifBox, 4, this.exifData);
            this.WriteCompressedMetadataBox(metadataContainer, JxlConstants.XmlBox, 0, this.xmpPayload);
        }

        int frameCount = source.Frames.Count;

        // An animation frame codes only the area that changed since its reference, as the PNG, GIF and WebP encoders do. The shared
        // animation helpers compare the source pixels, so supplied extra channels, which have no pixels to compare, keep full frames.
        bool crops = this.animated && this.encoder.ExtraChannels.Count == 0;

        // The frame copy holds the changed pixels, with transparent pixels in place of unchanged pixels when the frame blends.
        using ImageFrame<TPixel>? encodingFrame = crops ? new ImageFrame<TPixel>(configuration, this.size) : null;

        // The frame index records the codestream offset, the start time in ticks and the number of presented frames before each
        // listed frame.
        using IMemoryOwner<long>? indexOwner = this.encoder.WriteFrameIndex ? allocator.Allocate<long>(3 * frameCount) : null;
        Span<long> index = indexOwner is null ? [] : indexOwner.Memory.Span;
        int indexCount = 0;
        bool hasKeyframe = false;
        ulong startTicks = 0;
        int presentedCount = 0;

        // The source frame whose canvas reference slot 1 holds, or null when the next frame has no reference canvas.
        ImageFrame<TPixel>? reference = null;
        JxlVarDctEncoder? imageVarDct = this.varDct;

        for (int frameIndex = 0; frameIndex < frameCount; frameIndex++)
        {
            ImageFrame<TPixel> image = source.Frames[frameIndex];
            JxlFrameMetadata frameMetadata = image.Metadata.GetJxlMetadata();
            FrameDisposalMode disposal = frameMetadata.DisposalMode;
            bool last = frameIndex + 1 == frameCount;
            this.sourceFrameIndex = frameIndex;
            this.PrepareExpandedAlpha<TAlpha, TAlphaState, TAlphaDecode, TAlphaDecodeState>(in alphaState, in alphaDecodeState, cancellationToken);

            // The libjxl GIF and APNG inputs keep the canvas of the previous frame in reference slot 1. Each later frame blends onto that
            // slot, and the frame is saved there again when the next frame draws over it. A frame that restores the previous canvas is
            // not saved, so the slot keeps the earlier canvas. A frame after a background restore has no reference canvas. As in the
            // libjxl GIF input, that frame replaces the whole canvas, so the background color does not matter.
            ImageFrame<TPixel> frame = image;
            Rectangle bounds = new(Point.Empty, this.size);
            bool blend = false;
            uint blendSource = 0;

            if (reference is not null)
            {
                // The frame uses the blend mode of its metadata. ISO/IEC 18181-1 BlendingInfo selects the weight of a blend from the
                // extra channels. With no extra channel, the weight is opaque, so the frame can blend without alpha. A cropped
                // animation has only the derived channels, so a black channel without alpha leaves no channel for the weight. Only
                // that frame replaces the canvas. The next frame is not passed: a JPEG XL frame has no disposal area, so the bounds
                // need no pixels of it. The reference is never null here, so the canvas color is not used. With Over, a transparent
                // pixel keeps the reference pixel, so matching pixels become transparent.
                blend = frameMetadata.BlendMode == FrameBlendMode.Over && (this.derivedAlphaIndex >= 0 || this.extraChannels.Length == 0);

                // JxlBlending.ApplyColors combines the stored planes directly. It does not apply the configured transfer curve.
                AnimationBlendMode blendMode = blend ? AnimationBlendMode.EncodedOver : AnimationBlendMode.Source;
                (_, bounds) = AnimationUtilities.DeDuplicatePixels(
                    this.configuration, reference, image, null, encodingFrame!, Color.Transparent, Color.Transparent, blendMode);

                frame = encodingFrame!;
                blendSource = 1;
            }

            // Slot 1 holds the reference frame of the next frame. Without crops, no frame uses a reference.
            bool save = crops && !last && disposal is not (FrameDisposalMode.RestoreToBackground or FrameDisposalMode.RestoreToPrevious);
            reference = crops ? AnimationUtilities.SelectReferenceFrame(disposal, image, reference) : null;

            // A frame with patches writes its patch frame first. The frame index points at the first byte of the frame data.
            long frameOffset = this.codestreamLength + (this.containerStream is null ? 0 : this.codestream!.Position);

            // libjxl selects the layout by the frame size. A cropped lossy frame needs VarDCT planes of its own size. The core keeps
            // the image-size workspace for the full frames.
            this.SetFrameBounds(bounds);
            bool combined = this.layout.GroupCount == 1 && !this.encoder.Progressive;
            Span<uint> sectionSizes = this.sectionSizes.Memory.Span[..this.sectionCount];
            if (imageVarDct is not null && bounds.Size != this.size)
            {
                this.varDct = this.CreateVarDct(bounds.Size);
            }

            try
            {
                // Rewind the same pooled chunks for every frame. The recorded position bounds each payload,
                // so a smaller frame never emits bytes left over from its predecessor.
                payload.Position = 0;
                this.outputStream = payload;

                // The fast lossless mode writes its own LF-global with a global tree.
                if (this.fastLossless)
                {
                    this.WriteFastLosslessFrame<TPixel, TColor, TColorState, TAlpha, TAlphaState, TBlack, TBlackState, TAlphaDecode, TAlphaDecodeState>(
                        frame,
                        combined,
                        clearTransparent,
                        pixelRow,
                        floatRows,
                        sectionSizes,
                        output,
                        in colorState,
                        in alphaState,
                        in blackState,
                        in alphaDecodeState,
                        cancellationToken);
                }
                else
                {
                    // Every other frame has one global tree and one entropy code for all its modular streams, as libjxl codes them.
                    this.WriteFrame<TPixel, TColor, TColorState, TAlpha, TAlphaState, TBlack, TBlackState, TAlphaDecode, TAlphaDecodeState>(
                        frame,
                        stream,
                        combined,
                        clearTransparent,
                        pixelRow,
                        floatRows,
                        sectionSizes,
                        output,
                        in colorState,
                        in alphaState,
                        in blackState,
                        in alphaDecodeState,
                        cancellationToken);
                }

                long remaining = payload.Position;
                this.outputStream = stream;
                uint duration = 0;

                if (this.animated)
                {
                    duration = this.GetFrameDuration(frameMetadata.GetDisplayDuration(), last);
                }

                this.WriteFrameHeader(sectionSizes, duration, last, blend, blendSource, save, output);

                // Section lengths precede the entropy payload. Once the table is written, transfer this frame's
                // completed bytes directly from retained chunks without copying them through the output workspace.
                // In the container, one codestream box holds the retained codestream bytes and the payload of the frame.
                if (this.containerStream is Stream container)
                {
                    this.WriteCodestreamBox(container, remaining, last, cancellationToken);
                    payload.WriteTo(container, remaining, cancellationToken);
                }
                else
                {
                    payload.WriteTo(stream, remaining, cancellationToken);
                }

                // A keyframe has no crop, no blend and no patches, so a decoder can start there, as libjxl requires for its frame index.
                // The later frames must not use a canvas from before the keyframe: slot 1 then holds this frame or no reference canvas.
                // The index always lists the first frame. libjxl writes the box only when it lists a keyframe.
                bool keyframe = !blend && bounds.Size == this.size && !this.hasPatches && (last || reference is null || reference == image);
                if (!index.IsEmpty && (keyframe || frameIndex == 0))
                {
                    index[3 * indexCount] = frameOffset;
                    index[(3 * indexCount) + 1] = (long)startTicks;
                    index[(3 * indexCount) + 2] = presentedCount;
                    indexCount++;
                    hasKeyframe |= keyframe;
                }

                // A frame with no duration that is not the last frame is not presented. The decoder shows it with the next frame.
                startTicks += duration;
                if (duration != 0 || last)
                {
                    presentedCount++;
                }
            }
            finally
            {
                // Return to the image-size workspace, also when the frame fails, so that the core disposes each workspace once.
                if (this.varDct != imageVarDct)
                {
                    this.varDct!.Dispose();
                    this.varDct = imageVarDct;
                }
            }
        }

        if (hasKeyframe)
        {
            this.WriteFrameIndexBox(this.containerStream!, index[..(3 * indexCount)], (long)startTicks, presentedCount);
        }
    }

    /// <summary>
    /// Writes the frame index box after the last codestream box.
    /// </summary>
    /// <param name="container">The caller's stream.</param>
    /// <param name="entries">
    /// The codestream offset, the start time in ticks and the number of presented frames before each listed frame, in frame order.
    /// </param>
    /// <param name="totalTicks">The duration of the codestream in ticks.</param>
    /// <param name="presentedCount">The number of presented frames in the codestream.</param>
    /// <remarks>
    /// <para>
    /// The box holds the number of listed frames as a varint, then the tick duration in seconds as a 32-bit big-endian numerator and
    /// denominator, then three varints for each listed frame. The first varint is the offset of the frame from the previous listed frame,
    /// or from the codestream start for the first frame. The second varint is the time from the start of the frame to the start of the
    /// next listed frame, in ticks. For the last listed frame, it is the time to the end of the codestream. The third varint is the number
    /// of presented frames to the next listed frame, or to the end of the codestream for the last listed frame. A frame with no duration
    /// that is not the last frame is not presented. A varint holds seven bits in each byte, low bits first. The high bit of a byte marks
    /// that another byte follows.
    /// </para>
    /// <para>
    /// The offsets match libjxl. libjxl writes the tick duration 1/1000. This method writes the tick duration of the animation header,
    /// so the times use the ticks of the frame headers.
    /// </para>
    /// </remarks>
    private void WriteFrameIndexBox(Stream container, ReadOnlySpan<long> entries, long totalTicks, int presentedCount)
    {
        const int maximumVarintLength = 10;
        int entryCount = entries.Length / 3;

        // The box header, the entry count, the tick fraction, then three varints for each entry.
        int capacity = 8 + maximumVarintLength + 8 + (entryCount * 3 * maximumVarintLength);
        using IMemoryOwner<byte> owner = this.memoryAllocator.Allocate<byte>(capacity);
        Span<byte> box = owner.Memory.Span;
        int length = 8 + WriteVarint((ulong)entryCount, box[8..]);

        // One tick lasts the clock denominator over its numerator in seconds. A still image has no clock, so it keeps the libjxl value.
        BinaryPrimitives.WriteUInt32BigEndian(box[length..], this.animated ? this.ticksPerSecondDenominator : 1U);
        BinaryPrimitives.WriteUInt32BigEndian(box[(length + 4)..], this.animated ? this.ticksPerSecondNumerator : 1000U);
        length += 8;

        for (int i = 0; i < entryCount; i++)
        {
            ReadOnlySpan<long> entry = entries.Slice(3 * i, 3);
            bool lastEntry = i + 1 == entryCount;
            long offset = i == 0 ? entry[0] : entry[0] - entries[3 * (i - 1)];
            long ticks = (lastEntry ? totalTicks : entries[(3 * (i + 1)) + 1]) - entry[1];
            long frames = (lastEntry ? presentedCount : entries[(3 * (i + 1)) + 2]) - entry[2];
            length += WriteVarint((ulong)offset, box[length..]);
            length += WriteVarint((ulong)ticks, box[length..]);
            length += WriteVarint((ulong)frames, box[length..]);
        }

        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)length);
        BinaryPrimitives.WriteUInt32BigEndian(box[4..], JxlConstants.FrameIndexBox);
        container.Write(box[..length]);
    }

    /// <summary>
    /// Writes one varint of the frame index box: seven bits in each byte, low bits first, with the high bit set when a byte follows.
    /// </summary>
    /// <param name="value">The value to write.</param>
    /// <param name="destination">The destination. It holds at least 10 bytes.</param>
    /// <returns>The number of bytes written.</returns>
    private static int WriteVarint(ulong value, Span<byte> destination)
    {
        int length = 0;
        while (value >= 0x80)
        {
            destination[length++] = (byte)(value | 0x80);
            value >>= 7;
        }

        destination[length++] = (byte)value;
        return length;
    }

    /// <summary>
    /// Gets the bounds of one coding group in source coordinates, clipped to the frame.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel type.</typeparam>
    /// <param name="image">The source frame.</param>
    /// <param name="index">The group index, in raster order.</param>
    /// <returns>The group bounds.</returns>
    private Rectangle GetGroupBounds<TPixel>(ImageFrame<TPixel> image, int index)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int x = (index % this.layout.GroupColumns) * GroupDimension;
        int y = (index / this.layout.GroupColumns) * GroupDimension;
        return new(x, y, Math.Min(GroupDimension, image.Width - x), Math.Min(GroupDimension, image.Height - y));
    }

    /// <summary>
    /// Gets a supplied or derived extra channel's coded dimensions and grid reduction.
    /// </summary>
    /// <param name="index">The extra-channel index in encoded order.</param>
    /// <param name="frameSize">The size of the frame before resampling: the size of an image frame, or the size of a patch reference frame.</param>
    /// <param name="resampling">The factor by which the decoder upsamples the color of the frame: 1 or 2.</param>
    /// <returns>The channel layout before modular transforms.</returns>
    /// <remarks>
    /// The decoder upsamples an extra channel by the factor of its frame header field times two to the power of its dimension
    /// shift. That factor is at least the color upsampling. The frame header writes the field 2 for a channel without a shift
    /// in a resampled frame, and 1 for all other channels. The channel shift relative to the coded color is then the shift of
    /// that factor less the shift of the color upsampling.
    /// </remarks>
    private JxlModularChannelLayout GetExtraChannelLayout(int index, Size frameSize, int resampling)
    {
        int colorShift = BitOperations.Log2((uint)resampling);
        int factorShift = Math.Max(this.extraChannels[index].DimensionShift, colorShift);
        int shift = factorShift - colorShift;
        return new(new Size(((frameSize.Width - 1) >> factorShift) + 1, ((frameSize.Height - 1) >> factorShift) + 1), shift, shift);
    }

    /// <summary>
    /// Downsamples an extra channel without a dimension shift by the resampling of the frame, with the box average, as libjxl does.
    /// </summary>
    /// <param name="index">The extra-channel index in encoded order.</param>
    /// <param name="source">The channel at the frame size. The caller keeps the ownership.</param>
    /// <param name="cancellationToken">The token checked between rows.</param>
    /// <returns>The channel at the coded size. The caller owns it.</returns>
    /// <remarks>
    /// The source samples are already quantized to the channel precision. The box average of the samples is then quantized again.
    /// </remarks>
    private JxlModularChannel DownsampleExtraChannel(int index, JxlModularChannel source, CancellationToken cancellationToken)
    {
        MemoryAllocator allocator = this.memoryAllocator;
        JxlBitDepth depth = this.extraChannels[index].BitDepth;
        Size sourceSize = source.Size;
        JxlModularChannelLayout layout = this.GetExtraChannelLayout(index, this.frameBounds.Size, this.resampling);
        using Buffer2D<float> samples = allocator.Allocate2D<float>(sourceSize.Width, sourceSize.Height);
        using Buffer2D<float> reduced = allocator.Allocate2D<float>(layout.Size.Width, layout.Size.Height);
        for (int y = 0; y < sourceSize.Height; y++)
        {
            JxlSampleConverter.Convert(source.GetRow<int>(y), samples.DangerousGetRowSpan(y), depth, depth);
        }

        JxlDownsampler.DownsampleBox(samples, sourceSize.Width, sourceSize.Height, this.resampling, reduced, cancellationToken);
        JxlModularChannel destination = JxlModularChannel.Allocate(allocator, layout, false, AllocationOptions.None);
        for (int y = 0; y < layout.Size.Height; y++)
        {
            JxlSampleConverter.Encode(reduced.DangerousGetRowSpan(y)[..layout.Size.Width], destination.GetRow<int>(y), depth);
        }

        return destination;
    }

    /// <summary>
    /// Selects one supplied channel's packing operation before traversing its group scratch or modular channel rows.
    /// </summary>
    /// <param name="index">The supplied extra-channel index.</param>
    /// <param name="bounds">The borrowed source region in channel coordinates.</param>
    /// <param name="destination">The ready group scratch region or modular channel region.</param>
    /// <param name="cancellationToken">The token checked between rows.</param>
    private void EncodeSuppliedSamples(int index, Rectangle bounds, Buffer2DRegion<int> destination, CancellationToken cancellationToken)
    {
        Buffer2DRegion<float> source = this.encoder.ExtraChannels[index].Frames[this.sourceFrameIndex].GetRegion(bounds);
        JxlBitDepth depth = this.extraChannels[index].BitDepth;

        // Match the main color and alpha dispatch. Each closed worker keeps precision selection outside row traversal
        // and reuses the sample converter's SIMD arithmetic and scalar remainder without a second packing implementation.
        if (depth.ExponentBits == 0 && depth.BitsPerSample < 23)
        {
            EncodeSuppliedSamples<JxlSampleConverter.IntegerEncodingOperator, JxlSampleConverter.IntegerEncodingOperator>(
                source,
                destination,
                new JxlSampleConverter.IntegerEncodingOperator(depth.BitsPerSample),
                cancellationToken);
        }
        else if (depth.ExponentBits == 0)
        {
            EncodeSuppliedSamples<JxlSampleConverter.AccurateIntegerEncodingOperator, JxlSampleConverter.AccurateIntegerEncodingOperator>(
                source,
                destination,
                new JxlSampleConverter.AccurateIntegerEncodingOperator(depth.BitsPerSample),
                cancellationToken);
        }
        else if (depth.BitsPerSample == 32)
        {
            EncodeSuppliedSamples<JxlSampleConverter.Binary32Operator, EmptyState>(source, destination, default, cancellationToken);
        }
        else if (depth.BitsPerSample == 16 && depth.ExponentBits == 5)
        {
            EncodeSuppliedSamples<JxlSampleConverter.HalfEncodingOperator, EmptyState>(source, destination, default, cancellationToken);
        }
        else if (depth.ExponentBits == 8)
        {
            EncodeSuppliedSamples<JxlSampleConverter.Exponent8EncodingOperator, JxlSampleConverter.Exponent8EncodingOperator>(
                source,
                destination,
                new JxlSampleConverter.Exponent8EncodingOperator(depth.BitsPerSample),
                cancellationToken);
        }
        else
        {
            EncodeSuppliedSamples<JxlSampleConverter.CustomFloatEncodingOperator, JxlSampleConverter.CustomFloatEncodingOperator>(
                source,
                destination,
                new JxlSampleConverter.CustomFloatEncodingOperator(depth),
                cancellationToken);
        }
    }

    /// <summary>
    /// Packs supplied sample rows with the representation selected for this channel.
    /// </summary>
    /// <typeparam name="TOperation">The prepared sample packing operation.</typeparam>
    /// <typeparam name="TState">The type of the prepared state of <typeparamref name="TOperation"/>.</typeparam>
    /// <param name="source">The caller-owned reduced source region.</param>
    /// <param name="destination">The encoder-owned carrier target of the same dimensions.</param>
    /// <param name="state">The prepared state of the integer or floating-point operation, or the empty state.</param>
    /// <param name="cancellationToken">The token checked between rows.</param>
    private static void EncodeSuppliedSamples<TOperation, TState>(
        Buffer2DRegion<float> source,
        Buffer2DRegion<int> destination,
        in TState state,
        CancellationToken cancellationToken)
        where TOperation : struct, JxlSampleConverter.IConversionOperator<float, int, TState>
    {
        for (int y = 0; y < source.Height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            JxlSampleConverter.Encode<float, int, TOperation, TState>(source.DangerousGetRowSpan(y), destination.DangerousGetRowSpan(y), in state);
        }
    }

    /// <summary>
    /// Reconstructs reduced primary alpha with the same sample precision and phase filters as decoding.
    /// </summary>
    /// <typeparam name="TAlpha">The alpha packing operation selected before frame traversal.</typeparam>
    /// <typeparam name="TAlphaState">The type of the prepared state of <typeparamref name="TAlpha"/>.</typeparam>
    /// <typeparam name="TAlphaDecode">The matching primary-alpha reconstruction.</typeparam>
    /// <typeparam name="TAlphaDecodeState">The type of the prepared state of <typeparamref name="TAlphaDecode"/>.</typeparam>
    /// <param name="state">The prepared state of the alpha packing operation.</param>
    /// <param name="decodeState">The prepared state of the reconstruction for the primary alpha's declared precision.</param>
    /// <param name="cancellationToken">The token checked between rows and filter passes.</param>
    private void PrepareExpandedAlpha<TAlpha, TAlphaState, TAlphaDecode, TAlphaDecodeState>(
        in TAlphaState state,
        in TAlphaDecodeState decodeState,
        CancellationToken cancellationToken)
        where TAlpha : struct, JxlSampleConverter.IConversionOperator<float, int, TAlphaState>
        where TAlphaDecode : struct, JxlSampleConverter.IConversionOperator<int, float, TAlphaDecodeState>
    {
        if (this.expandedAlpha is not Buffer2D<float> destination || this.alphaUpsampler is not JxlUpsampler upsampler)
        {
            return;
        }

        Buffer2D<float> source = this.encoder.ExtraChannels[this.suppliedAlphaIndex].Frames[this.sourceFrameIndex];
        Span<int> carriers = this.sampleRegion.DangerousGetRowSpan(0);

        for (int y = 0; y < source.Height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadOnlySpan<float> input = source.DangerousGetRowSpan(y);
            Span<float> output = destination.DangerousGetRowSpan(y);

            // Convert the reduced row in chunks of the carrier row. The in-place upsampler then reads the complete reduced rectangle.
            for (int x = 0; x < source.Width; x += carriers.Length)
            {
                int count = Math.Min(carriers.Length, source.Width - x);
                JxlSampleConverter.Encode<float, int, TAlpha, TAlphaState>(input.Slice(x, count), carriers[..count], in state);
                JxlSampleConverter.Convert<int, TAlphaDecode, TAlphaDecodeState>(carriers[..count], output.Slice(x, count), in decodeState);
            }
        }

        upsampler.Apply(destination, new Size(source.Width, source.Height), 1 << this.extraChannels[this.suppliedAlphaIndex].DimensionShift, cancellationToken);
    }

    /// <summary>
    /// Converts the source rows of one fast lossless group into the group planes of the components.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel type.</typeparam>
    /// <typeparam name="TColor">The prepared color sample operation.</typeparam>
    /// <typeparam name="TColorState">The type of the prepared state of <typeparamref name="TColor"/>.</typeparam>
    /// <typeparam name="TAlpha">The prepared alpha sample operation.</typeparam>
    /// <typeparam name="TAlphaState">The type of the prepared state of <typeparamref name="TAlpha"/>.</typeparam>
    /// <typeparam name="TBlack">The prepared black sample operation.</typeparam>
    /// <typeparam name="TBlackState">The type of the prepared state of <typeparamref name="TBlack"/>.</typeparam>
    /// <typeparam name="TAlphaDecode">The prepared primary-alpha reconstruction.</typeparam>
    /// <typeparam name="TAlphaDecodeState">The type of the prepared state of <typeparamref name="TAlphaDecode"/>.</typeparam>
    /// <param name="image">The unchanged source frame.</param>
    /// <param name="bounds">The source rows and columns to convert, in image coordinates.</param>
    /// <param name="clearTransparent">Whether output conversion clears hidden transparent colors.</param>
    /// <param name="pixelRow">The borrowed working pixel row.</param>
    /// <param name="floatRows">The borrowed component and conversion workspace.</param>
    /// <param name="colorState">The prepared state of the color operation selected before traversal.</param>
    /// <param name="alphaState">The prepared state of the alpha operation selected before traversal.</param>
    /// <param name="blackState">The prepared state of the black operation selected before traversal.</param>
    /// <param name="alphaDecodeState">The prepared state of the primary-alpha reconstruction selected before traversal.</param>
    /// <param name="cancellationToken">The token checked before each source row.</param>
    private void ConvertRows<TPixel, TColor, TColorState, TAlpha, TAlphaState, TBlack, TBlackState, TAlphaDecode, TAlphaDecodeState>(
        ImageFrame<TPixel> image,
        Rectangle bounds,
        bool clearTransparent,
        Span<Vector4> pixelRow,
        Span<float> floatRows,
        in TColorState colorState,
        in TAlphaState alphaState,
        in TBlackState blackState,
        in TAlphaDecodeState alphaDecodeState,
        CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
        where TColor : struct, JxlSampleConverter.IConversionOperator<float, int, TColorState>
        where TAlpha : struct, JxlSampleConverter.IConversionOperator<float, int, TAlphaState>
        where TBlack : struct, JxlSampleConverter.IConversionOperator<float, int, TBlackState>
        where TAlphaDecode : struct, JxlSampleConverter.IConversionOperator<int, float, TAlphaDecodeState>
    {
        // A fast lossless frame has no supplied channels and no black, so its planes are the colors and then the derived alpha. Group
        // row y of component c is row (c * groupHeight) + y of the sample region.
        Span<Vector4> vectors = pixelRow[..bounds.Width];
        bool threeColors = this.colorComponents == 3;
        bool hasAlpha = this.derivedAlphaIndex >= 0;
        for (int y = 0; y < bounds.Height; y++)
        {
            this.ConvertRow<TPixel, TColor, TColorState, TAlpha, TAlphaState, TBlack, TBlackState, TAlphaDecode, TAlphaDecodeState>(
                image,
                bounds.X,
                bounds.Y + y,
                clearTransparent,
                vectors,
                floatRows,
                this.GetComponentRow(0, y)[..bounds.Width],
                threeColors ? this.GetComponentRow(1, y)[..bounds.Width] : [],
                threeColors ? this.GetComponentRow(2, y)[..bounds.Width] : [],
                [],
                hasAlpha ? this.GetComponentRow(this.colorComponents + this.derivedAlphaIndex, y)[..bounds.Width] : [],
                [],
                in colorState,
                in alphaState,
                in blackState,
                in alphaDecodeState,
                cancellationToken);
        }
    }

    /// <summary>
    /// Converts one source row into the coded samples of the frame: the XYB planes of a VarDCT frame or the integer rows of the colors,
    /// and the integer rows of the derived black and alpha.
    /// </summary>
    /// <remarks>
    /// The caller gives the destination rows, so each frame type converts straight into its own storage with no copy.
    /// </remarks>
    /// <typeparam name="TPixel">The source pixel type.</typeparam>
    /// <typeparam name="TColor">The prepared color sample operation.</typeparam>
    /// <typeparam name="TColorState">The type of the prepared state of <typeparamref name="TColor"/>.</typeparam>
    /// <typeparam name="TAlpha">The prepared alpha sample operation.</typeparam>
    /// <typeparam name="TAlphaState">The type of the prepared state of <typeparamref name="TAlpha"/>.</typeparam>
    /// <typeparam name="TBlack">The prepared black sample operation.</typeparam>
    /// <typeparam name="TBlackState">The type of the prepared state of <typeparamref name="TBlack"/>.</typeparam>
    /// <typeparam name="TAlphaDecode">The prepared primary-alpha reconstruction.</typeparam>
    /// <typeparam name="TAlphaDecodeState">The type of the prepared state of <typeparamref name="TAlphaDecode"/>.</typeparam>
    /// <param name="image">The unchanged source frame.</param>
    /// <param name="x">The first source column, in image coordinates.</param>
    /// <param name="y">The source row, in image coordinates.</param>
    /// <param name="clearTransparent">Whether output conversion clears hidden transparent colors.</param>
    /// <param name="vectors">The borrowed working pixel row, with the width of the row.</param>
    /// <param name="floatRows">The borrowed component and conversion workspace.</param>
    /// <param name="firstRow">The integer row of the first color, or empty for a VarDCT frame.</param>
    /// <param name="secondRow">The integer row of the second color, or empty for a VarDCT frame or one color.</param>
    /// <param name="thirdRow">The integer row of the third color, or empty for a VarDCT frame or one color.</param>
    /// <param name="blackRow">The integer row of the derived black, or empty without derived black.</param>
    /// <param name="alphaRow">The integer row of the derived alpha, or empty without derived alpha.</param>
    /// <param name="carriers">
    /// The carrier scratch of the supplied alpha, with the width of the row. It is read only when the colors use the supplied alpha.
    /// </param>
    /// <param name="colorState">The prepared state of the color operation selected before traversal.</param>
    /// <param name="alphaState">The prepared state of the alpha operation selected before traversal.</param>
    /// <param name="blackState">The prepared state of the black operation selected before traversal.</param>
    /// <param name="alphaDecodeState">The prepared state of the primary-alpha reconstruction selected before traversal.</param>
    /// <param name="cancellationToken">The token checked before the row.</param>
    private void ConvertRow<TPixel, TColor, TColorState, TAlpha, TAlphaState, TBlack, TBlackState, TAlphaDecode, TAlphaDecodeState>(
        ImageFrame<TPixel> image,
        int x,
        int y,
        bool clearTransparent,
        Span<Vector4> vectors,
        Span<float> floatRows,
        Span<int> firstRow,
        Span<int> secondRow,
        Span<int> thirdRow,
        Span<int> blackRow,
        Span<int> alphaRow,
        Span<int> carriers,
        in TColorState colorState,
        in TAlphaState alphaState,
        in TBlackState blackState,
        in TAlphaDecodeState alphaDecodeState,
        CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
        where TColor : struct, JxlSampleConverter.IConversionOperator<float, int, TColorState>
        where TAlpha : struct, JxlSampleConverter.IConversionOperator<float, int, TAlphaState>
        where TBlack : struct, JxlSampleConverter.IConversionOperator<float, int, TBlackState>
        where TAlphaDecode : struct, JxlSampleConverter.IConversionOperator<int, float, TAlphaDecodeState>
    {
        cancellationToken.ThrowIfCancellationRequested();
        PixelOperations<TPixel> pixelOperations = PixelOperations<TPixel>.Instance;
        int width = vectors.Length;
        Span<float> first = floatRows[..width];
        Span<float> second = floatRows.Slice(this.groupWidth, width);
        Span<float> third = floatRows.Slice(2 * this.groupWidth, width);
        Span<float> black = this.hasBlack ? floatRows.Slice(3 * this.groupWidth, width) : [];
        Span<float> alpha = floatRows.Slice((this.hasBlack ? 4 : 3) * this.groupWidth, width);
        Span<float> scratch = this.profileConverter is null
            ? [] : floatRows.Slice((this.hasBlack ? 5 : 4) * this.groupWidth, (this.hasBlack ? 7 : 3) * width);

        ReadOnlySpan<TPixel> source = image.PixelBuffer.DangerousGetRowSpan(y).Slice(x, width);
        pixelOperations.ToVector4WithoutCompanding(this.configuration, source, vectors, PixelVectorRepresentation.UnassociatedNormalized);

        if (this.suppliedAlphaIndex >= 0 && (this.alphaAssociated || clearTransparent))
        {
            // Alpha is replaced after unpacking source pixels. Source association still belongs to TPixel.
            // Use the quantized, reconstructed alpha because that is what native output unpremultiplies.
            if (this.expandedAlpha is Buffer2D<float> expanded)
            {
                expanded.DangerousGetRowSpan(y).Slice(x, width).CopyTo(alpha);
            }
            else
            {
                Buffer2D<float> input = this.encoder.ExtraChannels[this.suppliedAlphaIndex].Frames[this.sourceFrameIndex];
                JxlSampleConverter.Encode<float, int, TAlpha, TAlphaState>(
                    input.DangerousGetRowSpan(y).Slice(x, width),
                    carriers,
                    in alphaState);

                JxlSampleConverter.Convert<int, TAlphaDecode, TAlphaDecodeState>(carriers, alpha, in alphaDecodeState);
            }

            // Shared deinterleave/interleave workers preserve RGB bits and replace W across all SIMD widths and tails.
            SimdUtils.DeinterleaveFloatPlanes(vectors, first, second, third, []);
            SimdUtils.InterleaveFloatPlanes(first, second, third, alpha, vectors);
        }

        if (clearTransparent)
        {
            EncodingUtilities.ReplaceTransparentPixels(vectors);
        }

        // VarDCT quantizes frequency coefficients. The encoder keeps the converted XYB samples at float precision until the
        // forward transform, so the converter writes them straight into the whole-frame planes. Modular sample quantization does
        // not apply there. The row is in image coordinates, and a cropped frame starts at its origin on the image canvas.
        JxlVarDctEncoder? varDct = this.varDct;
        int frameX = x - this.frameBounds.X;
        int frameY = y - this.frameBounds.Y;
        Span<float> firstOutput = varDct is null ? first : varDct.GetColorRow(0, frameY).Slice(frameX, width);
        Span<float> secondOutput = varDct is null ? second : varDct.GetColorRow(1, frameY).Slice(frameX, width);
        Span<float> thirdOutput = varDct is null ? third : varDct.GetColorRow(2, frameY).Slice(frameX, width);

        // The paired converter owns device conversion, association and the coding color transform.
        // Its scratch does not overlap its outputs. All storage belongs to this operation.
        this.colorConverter.ConvertFromRgb(
            vectors,
            firstOutput,
            this.colorComponents == 1 ? [] : secondOutput,
            this.colorComponents == 1 ? [] : thirdOutput,
            black,
            this.hasAlpha ? alpha : [],
            this.alphaAssociated,
            this.profileConverter,
            scratch);

        if (varDct is not null)
        {
            // The smoothing of the invisible samples reads the alpha of the neighbor rows, so the encoder keeps the whole alpha plane.
            if (varDct.SmoothsInvisible)
            {
                alpha.CopyTo(varDct.GetAlphaRow(frameY)[frameX..]);
            }

            // The XYB converter expands the borrowed row to linear sRGB in place before its forward transform. The butteraugli
            // search uses these values as its reference. The search needs the values before the forward XYB, because the forward
            // XYB clamps negative mixed values.
            if (varDct.UsesLinearFrame)
            {
                SimdUtils.DeinterleaveFloatPlanes(
                    vectors,
                    varDct.GetLinearRow(0, frameY).Slice(frameX, width),
                    varDct.GetLinearRow(1, frameY).Slice(frameX, width),
                    varDct.GetLinearRow(2, frameY).Slice(frameX, width),
                    []);
            }
        }
        else
        {
            JxlSampleConverter.Encode<float, int, TColor, TColorState>(first, firstRow, in colorState);

            if (this.colorComponents == 3)
            {
                JxlSampleConverter.Encode<float, int, TColor, TColorState>(second, secondRow, in colorState);
                JxlSampleConverter.Encode<float, int, TColor, TColorState>(third, thirdRow, in colorState);
            }
        }

        if (this.derivedBlackIndex >= 0)
        {
            JxlSampleConverter.Encode<float, int, TBlack, TBlackState>(black, blackRow, in blackState);
        }

        if (this.derivedAlphaIndex >= 0)
        {
            JxlSampleConverter.Encode<float, int, TAlpha, TAlphaState>(alpha, alphaRow, in alphaState);
        }
    }

    /// <summary>
    /// Writes the image dimensions, color model and declared component precision.
    /// </summary>
    /// <param name="output">The retained output buffer.</param>
    private void WriteImageHeader(Span<byte> output)
    {
        this.WriteBits(16, 0x0AFF, output);
        this.WriteBits(1, 0, output); // General dimensions, including sizes that are not multiples of eight.
        this.WriteU32((uint)this.size.Height, (9, 1), (13, 1), (18, 1), (30, 1), output);
        this.WriteBits(3, 0, output); // Explicit width instead of an aspect-ratio code.
        this.WriteU32((uint)this.size.Width, (9, 1), (13, 1), (18, 1), (30, 1), output);
        this.WriteBits(1, 0, output); // Explicit image metadata.
        bool extraFields = this.animated || this.intensityTarget != 255F || this.orientation != ExifOrientationMode.TopLeft;
        this.WriteBits(1, extraFields ? 1U : 0U, output);

        if (extraFields)
        {
            this.WriteBits(3, this.orientation - 1U, output); // Orientation changes display coordinates, not stored dimensions.
            this.WriteBits(1, 0, output); // No intrinsic display size.
            this.WriteBits(1, 0, output); // No preview.
            this.WriteBits(1, this.animated ? 1U : 0U, output);
        }

        if (this.animated)
        {
            this.WriteU32(this.ticksPerSecondNumerator, (0, 100), (0, 1000), (10, 1), (30, 1), output);
            this.WriteU32(this.ticksPerSecondDenominator, (0, 1), (0, 1001), (8, 1), (10, 1), output);
            this.WriteU32(this.repeatCount, (0, 0), (3, 0), (16, 0), (32, 0), output);
            this.WriteBits(1, 0, output); // No timecodes.
        }

        this.WriteBitDepth(this.bitDepth, output);

        // Without channel transforms, samples below 15 declared bits and their gradient residuals fit signed 16-bit storage.
        // This promise describes the encoded values; the encoder's int workspace does not determine it.
        this.WriteBits(1, this.narrowSamples ? 1U : 0U, output);
        this.WriteU32((uint)this.extraChannels.Length, (0, 0), (0, 1), (4, 2), (12, 1), output);

        foreach (JxlExtraChannelMetadata channel in this.extraChannels)
        {
            this.WriteExtraChannel(channel, output);
        }

        this.WriteBits(1, this.usesXyb ? 1U : 0U, output);

        if (this.profile is not null)
        {
            this.WriteBits(1, 0, output); // Explicit color encoding.
            this.WriteBits(1, 1, output); // The embedded profile declares the device encoding.
            this.WriteU32((uint)this.colorType, (0, 0), (0, 1), (4, 2), (6, 18), output);
        }
        else if (this.colorType == JxlColorType.Rgb && this.whitePoint == KnownIlluminants.D65Chromaticity
            && this.primaries.Equals(KnownRgbWorkingSpaces.SRgb.ChromaticityCoordinates) && this.gamma is null
            && this.transferCharacteristics == CicpTransferCharacteristics.Iec61966_2_1
            && this.renderingIntent == IccRenderingIntent.MediaRelativeColorimetric)
        {
            this.WriteBits(1, 1, output); // Default compact sRGB encoding.
        }
        else
        {
            this.WriteBits(1, 0, output); // Explicit compact color encoding.
            this.WriteBits(1, 0, output); // No embedded ICC profile.
            this.WriteBits(2, this.colorType == JxlColorType.Luminance ? 1U : 0U, output);
            uint white = this.whitePoint == KnownIlluminants.D65Chromaticity ? 1U
                : this.whitePoint == KnownIlluminants.EChromaticity ? 10U
                : this.whitePoint == KnownIlluminants.DciP3Chromaticity ? 11U : 2U;

            this.WriteU32(white, (0, 0), (0, 1), (4, 2), (6, 18), output);

            if (white == 2)
            {
                this.WriteChromaticity(this.whitePoint, output);
            }

            if (this.colorType != JxlColorType.Luminance)
            {
                uint primaries = this.primaries.Equals(KnownRgbWorkingSpaces.SRgb.ChromaticityCoordinates) ? 1U
                    : this.primaries.Equals(KnownRgbWorkingSpaces.Rec2020.ChromaticityCoordinates) ? 9U
                    : this.primaries.Equals(KnownRgbWorkingSpaces.DisplayP3.ChromaticityCoordinates) ? 11U : 2U;

                this.WriteU32(primaries, (0, 0), (0, 1), (4, 2), (6, 18), output);

                if (primaries == 2)
                {
                    this.WriteChromaticity(this.primaries.R, output);
                    this.WriteChromaticity(this.primaries.G, output);
                    this.WriteChromaticity(this.primaries.B, output);
                }
            }

            this.WriteBits(1, this.gamma.HasValue ? 1U : 0U, output);

            if (this.gamma is uint gamma)
            {
                this.WriteBits(24, gamma, output);
            }
            else
            {
                this.WriteU32((uint)this.transferCharacteristics, (0, 0), (0, 1), (4, 2), (6, 18), output);
            }

            this.WriteU32((uint)this.renderingIntent, (0, 0), (0, 1), (4, 2), (6, 18), output);
        }

        if (extraFields)
        {
            bool defaultToneMapping = this.intensityTarget == 255F;
            this.WriteBits(1, defaultToneMapping ? 1U : 0U, output);

            if (!defaultToneMapping)
            {
                this.WriteBits(16, HalfTypeHelper.Pack(this.intensityTarget), output);
                this.WriteBits(16, 0, output); // Minimum luminance is zero nits.
                this.WriteBits(1, 0, output); // The linear threshold is in nits, not a fraction of the display peak.
                this.WriteBits(16, 0, output); // No linear segment below the transfer function.
            }
        }

        this.WriteBits(2, 0, output); // No image extensions.
        this.WriteBits(1, 1, output); // Default custom transform data.

        if (this.profile is not null)
        {
            this.WriteIccProfile(this.profileData.Span, output);
        }

        this.FlushBits(output);
    }

    /// <summary>
    /// Writes a custom chromaticity with the format's signed-millionths coordinates.
    /// </summary>
    /// <param name="value">The coordinate already rounded to the serialized grid during setup.</param>
    /// <param name="output">The output byte workspace.</param>
    private void WriteChromaticity(CieXyChromaticityCoordinates value, Span<byte> output)
    {
        int x = (int)MathF.Round(value.X * 1_000_000F);
        int y = (int)MathF.Round(value.Y * 1_000_000F);

        // Zigzag maps signed integers to 0, -1, 1, -2, 2. Setup and metadata validation ensure 22-bit storage.
        this.WriteU32(JxlSignedPacking.PackSigned(x), (19, 0), (19, 524288), (20, 1048576), (21, 2097152), output);
        this.WriteU32(JxlSignedPacking.PackSigned(y), (19, 0), (19, 524288), (20, 1048576), (21, 2097152), output);
    }

    /// <summary>
    /// Writes one extra-channel descriptor, including its type-specific rendering fields.
    /// </summary>
    /// <param name="channel">The declared type, sample precision, spatial reduction and rendering fields.</param>
    /// <param name="output">The borrowed output byte buffer.</param>
    private void WriteExtraChannel(JxlExtraChannelMetadata channel, Span<byte> output)
    {
        JxlExtraChannelType type = channel.Type;
        bool associated = channel.AlphaRepresentation == PixelAlphaRepresentation.Associated;
        string name = channel.Name;
        bool defaults = type == JxlExtraChannelType.Alpha && channel.BitDepth == new JxlBitDepth(8, 0)
            && !associated && name.Length == 0 && channel.DimensionShift == 0;
        this.WriteBits(1, defaults ? 1U : 0U, output);

        if (defaults)
        {
            return;
        }

        this.WriteU32((uint)type, (0, 0), (0, 1), (4, 2), (6, 18), output);
        this.WriteBitDepth(channel.BitDepth, output);
        this.WriteU32(channel.DimensionShift, (0, 0), (0, 3), (0, 4), (3, 1), output);
        int count = Encoding.UTF8.GetByteCount(name);
        this.WriteU32((uint)count, (0, 0), (4, 0), (5, 16), (10, 48), output);

        // Channel metadata bounds this label to 1071 UTF-8 bytes. This setup scratch is not retained by any row.
        Span<byte> bytes = stackalloc byte[count];
        Encoding.UTF8.GetBytes(name, bytes);

        foreach (byte value in bytes[..count])
        {
            this.WriteBits(8, value, output);
        }

        if (type == JxlExtraChannelType.Alpha)
        {
            this.WriteBits(1, associated ? 1U : 0U, output);
        }
        else if (type == JxlExtraChannelType.SpotColor)
        {
            this.WriteBits(16, HalfTypeHelper.Pack(channel.SpotColor.X), output);
            this.WriteBits(16, HalfTypeHelper.Pack(channel.SpotColor.Y), output);
            this.WriteBits(16, HalfTypeHelper.Pack(channel.SpotColor.Z), output);
            this.WriteBits(16, HalfTypeHelper.Pack(channel.SpotColor.W), output);
        }
        else if (type == JxlExtraChannelType.ColorFilterArray)
        {
            this.WriteU32(channel.ColorFilterArrayChannel, (0, 1), (2, 0), (4, 3), (8, 19), output);
        }
    }

    /// <summary>
    /// Writes the ICC stream of the profile: the stream length, then the prediction stream through the entropy writer.
    /// </summary>
    /// <param name="data">The profile bytes. A valid profile has at least the 128 header bytes.</param>
    /// <param name="output">The borrowed output byte buffer.</param>
    private void WriteIccProfile(ReadOnlySpan<byte> data, Span<byte> output)
    {
        int capacity = JxlIccPrediction.GetStreamCapacity(data.Length);
        using IMemoryOwner<byte> streamOwner = this.memoryAllocator.Allocate<byte>(capacity);
        using IMemoryOwner<uint> tagOwner = this.memoryAllocator.Allocate<uint>(data.Length, AllocationOptions.Clean);
        int length = JxlIccPrediction.Predict(data, streamOwner.GetSpan()[..capacity], tagOwner.GetSpan()[..data.Length]);
        ReadOnlySpan<byte> bytes = streamOwner.GetSpan()[..length];
        this.WriteU64((ulong)length, output);

        // The ICC stream has 41 contexts and no row width. The context of each byte comes from the two stream bytes before it, as the
        // decoder computes it. The loop is scalar: the stream is about as long as the profile, a few kilobytes for each image. The
        // stream is the one stream of its token buffers, and a valid profile gives at least one stream byte.
        using Buffer2D<uint> valueBuffer = this.memoryAllocator.Allocate2D<uint>(length, 1, true);
        using Buffer2D<uint> contextBuffer = this.memoryAllocator.Allocate2D<uint>(length, 1, true);
        Span<uint> values = valueBuffer.DangerousGetRowSpan(0);
        Span<uint> contexts = contextBuffer.DangerousGetRowSpan(0);
        for (int i = 0; i < length; i++)
        {
            values[i] = bytes[i];
            contexts[i] = (uint)JxlIccPrediction.GetContext(i, bytes);
        }

        // libjxl codes the ICC stream with forced prefix codes and the optimal copy search at every effort.
        JxlEntropyOptions options = JxlEntropyOptions.ForIcc(length);
        this.WriteSampleStream(options, valueBuffer, contextBuffer, length, JxlConstants.IccContextCount, 0, output, this.entropyScratch);
    }

    /// <summary>
    /// Writes a JPEG XL unsigned 64-bit field with the format's bounded continuation groups.
    /// </summary>
    /// <param name="value">The field value.</param>
    /// <param name="output">The borrowed output byte buffer.</param>
    private void WriteU64(ulong value, Span<byte> output)
    {
        if (value == 0)
        {
            this.WriteBits(2, 0, output);
        }
        else if (value <= 16)
        {
            this.WriteBits(2, 1, output);
            this.WriteBits(4, (uint)value - 1, output);
        }
        else if (value <= 272)
        {
            this.WriteBits(2, 2, output);
            this.WriteBits(8, (uint)value - 17, output);
        }
        else
        {
            this.WriteBits(2, 3, output);
            this.WriteBits(12, (uint)value & 4095U, output);
            value >>= 12;

            // Twelve initial bits leave six full bytes and a final four-bit group. The last group has no stop bit.
            for (int shift = 12; shift <= 60; shift += 8)
            {
                this.WriteBits(1, value != 0 ? 1U : 0U, output);

                if (value == 0)
                {
                    break;
                }

                int width = shift == 60 ? 4 : 8;
                this.WriteBits(width, (uint)value & ((1U << width) - 1), output);
                value >>= width;
            }
        }
    }

    /// <summary>
    /// Writes the declared integer or floating-point sample layout.
    /// </summary>
    /// <param name="bitDepth">The validated sample precision, independent of carrier storage.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteBitDepth(JxlBitDepth bitDepth, Span<byte> output)
    {
        bool floating = bitDepth.ExponentBits != 0;
        this.WriteBits(1, floating ? 1U : 0U, output);

        if (floating)
        {
            this.WriteU32(bitDepth.BitsPerSample, (0, 32), (0, 16), (0, 24), (6, 1), output);
            this.WriteBits(4, (uint)(bitDepth.ExponentBits - 1), output);
        }
        else
        {
            this.WriteU32(bitDepth.BitsPerSample, (0, 8), (0, 10), (0, 12), (6, 1), output);
        }
    }

    /// <summary>
    /// Converts the byte length of one frame section to its TOC entry.
    /// </summary>
    /// <param name="length">The section length in bytes. The section is part of the retained payload stream.</param>
    /// <returns>The section length that <see cref="WriteFrameHeader"/> writes to the TOC.</returns>
    /// <exception cref="ImageFormatException">The section is longer than a TOC entry can store.</exception>
    private static uint GetSectionSize(long length)
    {
        // The payload is a ChunkedMemoryStream, so its length has no int or uint bound.
        // A TOC entry is U32(Bits(10), BitsOffset(14, 1024), BitsOffset(22, 17408), BitsOffset(30, 4211712)).
        // Thus the largest section is 4211712 + 2^30 - 1 bytes.
        const long maximumSectionSize = 4211712 + (1L << 30) - 1;
        if (length > maximumSectionSize)
        {
            throw new ImageFormatException($"Image is too large to encode with a section of {length} bytes for JPEG XL format.");
        }

        return (uint)length;
    }

    /// <summary>
    /// Writes the header of a displayed frame with its canvas area, its blending, its reference slot and its ordered section lengths.
    /// </summary>
    /// <param name="sectionSizes">The complete ordered byte lengths, including empty DC/HF sections.</param>
    /// <param name="duration">The display duration in sequence-clock ticks.</param>
    /// <param name="last">Whether this is the final displayed frame.</param>
    /// <param name="blend">Whether the frame blends onto its reference with its alpha. Otherwise it replaces the samples it covers.</param>
    /// <param name="source">The reference slot below the frame: the samples outside its area, and the background of a blend.</param>
    /// <param name="save">Whether the decoder saves the canvas of the frame in reference slot 1 for the next frames.</param>
    /// <param name="output">The retained output buffer.</param>
    /// <remarks>
    /// The frame covers <see cref="frameBounds"/>. As in libjxl, every extra channel uses the blending of the color, and the blend
    /// uses the first alpha channel. libjxl does not clamp the alpha of a blend from an APNG input, so the clamp flag is clear.
    /// </remarks>
    private void WriteFrameHeader(ReadOnlySpan<uint> sectionSizes, uint duration, bool last, bool blend, uint source, bool save, Span<byte> output)
    {
        // Lossless frames use modular samples. Lossy frames use XYB VarDCT with the transforms that the effort selects.
        // Both paths keep full-resolution color. VarDCT uses 256-pixel coding groups, modular frames select their group size.
        this.WriteBits(1, 0, output); // Explicit frame fields.
        this.WriteBits(2, 0, output); // Regular displayed frame.
        this.WriteBits(1, this.usesXyb ? 0U : 1U, output);

        // The frame feature flags: the patch flag, or the LF frame flag of a progressive VarDCT frame. Progressive frames have no patches.
        bool usesLfFrame = this.varDct?.LfFrame is not null;
        this.WriteU64((this.hasPatches ? JxlFrameHeader.Patches : 0) | (usesLfFrame ? JxlFrameHeader.UseLowFrequencyFrame : 0), output);

        if (!this.usesXyb)
        {
            this.WriteBits(1, 0, output); // Original-color samples do not use JPEG YCbCr.
        }

        // The color upsampling: code 0 for 1, code 1 for 2. In a resampled frame, an extra channel without a dimension shift has the
        // upsampling 2. The other extra channels have no reduction beyond their dimension shift, which is at least the color upsampling.
        // A frame with an LF frame has no upsampling fields: it is never resampled.
        if (!usesLfFrame)
        {
            this.WriteBits(2, this.resampling == 1 ? 0U : 1U, output);

            for (int i = this.colorComponents; i < this.componentCount; i++)
            {
                bool reduced = this.resampling != 1 && this.extraChannels[i - this.colorComponents].DimensionShift == 0;
                this.WriteBits(2, reduced ? 1U : 0U, output);
            }
        }

        if (this.varDct is JxlVarDctEncoder varDct)
        {
            this.WriteBits(3, (uint)varDct.XQuantizationScale, output);
            this.WriteBits(3, (uint)varDct.BQuantizationScale, output);
        }
        else
        {
            this.WriteBits(2, (uint)this.layout.GroupSizeShift, output); // The group size is 128 pixels shifted left by this value.
        }

        this.WritePasses(output);

        // A frame that does not cover the image writes its origin and its size. The origin fields hold signed values with the low bit as
        // the sign, so a nonnegative origin is twice its value. The size is in image pixels, before resampling.
        Rectangle bounds = this.frameBounds;
        bool crop = bounds.Size != this.size;
        this.WriteBits(1, crop ? 1U : 0U, output);
        if (crop)
        {
            this.WriteU32(JxlSignedPacking.PackSigned(bounds.X), (8, 0), (11, 256), (14, 2304), (30, 18688), output);
            this.WriteU32(JxlSignedPacking.PackSigned(bounds.Y), (8, 0), (11, 256), (14, 2304), (30, 18688), output);
            this.WriteU32((uint)bounds.Width, (8, 0), (11, 256), (14, 2304), (30, 18688), output);
            this.WriteU32((uint)bounds.Height, (8, 0), (11, 256), (14, 2304), (30, 18688), output);
        }

        // The blending of the color, then of each extra channel (ISO/IEC 18181-1, BlendingInfo): mode 0 replaces, mode 2 blends with
        // alpha. When the image has extra channels, the blend writes the alpha channel index and the clamp flag. A cropped animation
        // has no supplied channels, and the caller blends with extra channels only when the derived alpha channel exists. With no
        // extra channel, the blend has no index and no clamp flag, and its weight is opaque. A frame that blends or does not cover the
        // image writes the reference slot below it.
        uint mode = blend ? 2U : 0U;
        bool weighted = blend && this.extraChannels.Length > 0;
        for (int i = 0; i <= this.extraChannels.Length; i++)
        {
            this.WriteU32(mode, (0, 0), (0, 1), (0, 2), (2, 3), output);
            if (weighted)
            {
                this.WriteU32((uint)this.derivedAlphaIndex, (0, 0), (0, 1), (0, 2), (3, 3), output);
                this.WriteBits(1, 0, output); // No alpha clamp.
            }

            if (blend || crop)
            {
                this.WriteBits(2, source, output);
            }
        }

        if (this.animated)
        {
            this.WriteU32(duration, (0, 0), (0, 1), (8, 0), (32, 0), output);
        }

        this.WriteBits(1, last ? 1U : 0U, output);

        if (!last)
        {
            // The frame has a nonzero duration, so only a nonzero slot keeps it as a reference. A saved frame that replaces the whole
            // canvas then chooses when the decoder saves it. As in libjxl, it saves the canvas after the color transform, which the next
            // frames blend with.
            this.WriteBits(2, save ? 1U : 0U, output);
            if (save && !blend && !crop)
            {
                this.WriteBits(1, 0, output);
            }
        }

        this.WriteBits(2, 0, output); // Empty frame name.
        this.WriteFrameHeaderEnd(
            this.varDct?.UsesGaborish ?? false,
            this.varDct?.EpfIterations ?? 0,
            sectionSizes,
            2 + this.layout.DcGroupCount,
            this.GroupOrder,
            output);
    }

    /// <summary>
    /// Writes the passes of a frame (ISO/IEC 18181-1, Passes): one pass, or the progressive passes of the image.
    /// </summary>
    /// <param name="output">The retained output buffer.</param>
    /// <remarks>
    /// A progressive XYB image has three passes in all its frames with passes: the VarDCT frames and their LF frames. A progressive lossless
    /// frame has two passes.
    /// </remarks>
    private void WritePasses(Span<byte> output)
    {
        this.WriteBits(2, this.encoder.Progressive ? this.usesXyb ? 2U : 1U : 0U, output);

        if (this.encoder.Progressive)
        {
            this.WriteBits(2, this.usesXyb ? 2U : 1U, output);

            // libjxl writes the shift 1 for the first pass of a progressive lossless frame. A modular frame has no coefficients, so the
            // shift has no effect on its samples. The first pass of a VarDCT frame keeps the full coefficient precision.
            this.WriteBits(2, this.usesXyb ? 0U : 1U, output);

            if (this.usesXyb)
            {
                this.WriteBits(2, 0, output); // Second-pass coefficients also retain their full precision.
                this.WriteBits(2, 2, output); // Quarter-resolution display after the 2x2 frequency region.
            }

            this.WriteBits(2, 1, output); // Half-resolution display stage.
            this.WriteBits(2, 0, output); // The first display stage ends after pass zero.

            if (this.usesXyb)
            {
                this.WriteBits(2, 1, output); // The half-resolution stage ends after the 3x3 frequency region.
            }
        }
    }

    /// <summary>
    /// Writes the last frame header fields: the restoration filter, the frame extensions and the table of contents.
    /// </summary>
    /// <param name="gaborish">Whether the frame uses Gaborish with the default weights.</param>
    /// <param name="iterations">
    /// The number of EPF iterations, from 0 to 3, with the default parameters. If the count is not zero, this method also writes the
    /// sharpness field. Only VarDCT frames have this field, so a modular frame passes 0.
    /// </param>
    /// <param name="sectionSizes">The byte lengths of the sections, in the order of the frame data.</param>
    /// <param name="firstGroupSection">The index of the first group section: two plus the DC group count.</param>
    /// <param name="groupOrder">
    /// The group of each group section of a pass, in the order of the frame data, or empty for the natural order. Every pass has the order.
    /// </param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteFrameHeaderEnd(
        bool gaborish,
        int iterations,
        ReadOnlySpan<uint> sectionSizes,
        int firstGroupSection,
        ReadOnlySpan<int> groupOrder,
        Span<byte> output)
    {
        // The restoration filter (ISO/IEC 18181-1, RestorationFilter). The all-default form selects Gaborish with default weights and two
        // EPF iterations with default parameters, so it replaces the explicit fields when the frame uses exactly those.
        if (gaborish && iterations == 2)
        {
            this.WriteBits(1, 1, output);
        }
        else
        {
            this.WriteBits(1, 0, output);
            this.WriteBits(1, gaborish ? 1U : 0U, output);
            if (gaborish)
            {
                this.WriteBits(1, 0, output); // Default Gaborish weights.
            }

            this.WriteBits(2, (uint)iterations, output);
            if (iterations != 0)
            {
                this.WriteBits(1, 0, output); // Default VarDCT sharpness factors.
                this.WriteBits(1, 0, output); // Default component distance scales and flush thresholds.
                this.WriteBits(1, 0, output); // Default quantization, pass and border multipliers.
            }

            this.WriteBits(2, 0, output); // No restoration extensions.
        }

        this.WriteBits(2, 0, output); // No frame extensions.

        // The TOC permutation maps each section to its position in the frame data (ISO/IEC 18181-1, TOC). The global sections keep
        // their positions. Group g of each pass is at the position of its entry in the group order.
        this.WriteBits(1, groupOrder.IsEmpty ? 0U : 1U, output);
        if (!groupOrder.IsEmpty)
        {
            // The permutation and its tree share one buffer. The tokens are the one stream of their own token buffers.
            int count = sectionSizes.Length;
            using IMemoryOwner<uint> permutationOwner = this.memoryAllocator.Allocate<uint>(2 * (count + 1));
            using Buffer2D<uint> valueBuffer = this.memoryAllocator.Allocate2D<uint>(count + 1, 1, true);
            using Buffer2D<uint> contextBuffer = this.memoryAllocator.Allocate2D<uint>(count + 1, 1, true);
            Span<uint> permutationStorage = permutationOwner.GetSpan();
            Span<uint> permutation = permutationStorage[..count];
            Span<uint> tree = permutationStorage.Slice(count + 1, count + 1);
            Span<uint> values = valueBuffer.DangerousGetRowSpan(0);
            Span<uint> contexts = contextBuffer.DangerousGetRowSpan(0);
            for (int i = 0; i < firstGroupSection; i++)
            {
                permutation[i] = (uint)i;
            }

            for (int passStart = firstGroupSection; passStart < count; passStart += groupOrder.Length)
            {
                for (int i = 0; i < groupOrder.Length; i++)
                {
                    permutation[passStart + groupOrder[i]] = (uint)(passStart + i);
                }
            }

            // libjxl writes the permutation tokens with the default histogram parameters.
            int tokenCount = JxlCoefficientOrderEncoder.TokenizePermutation(permutation, tree, 0, values, contexts);
            this.WriteSampleStream(
                JxlEntropyOptions.ForDefaultHistograms(),
                valueBuffer,
                contextBuffer,
                tokenCount,
                JxlPermutation.ContextCount,
                0,
                output,
                this.entropyScratch);
        }

        this.WriteBits((-this.pendingBits) & 7, 0, output);

        foreach (uint size in sectionSizes)
        {
            this.WriteU32(size, (10, 0), (14, 1024), (22, 17408), (30, 4211712), output);
        }

        this.FlushBits(output);
    }

    /// <summary>
    /// Writes the header of a patch reference frame and its ordered section lengths.
    /// </summary>
    /// <param name="size">The size of the patch frame.</param>
    /// <param name="groupSizeShift">The group size shift of the patch frame.</param>
    /// <param name="sectionSizes">The complete ordered byte lengths of the sections.</param>
    /// <param name="output">The retained output buffer.</param>
    /// <remarks>
    /// The frame is a modular frame of the reference-only type (ISO/IEC 18181-1, FrameHeader). The decoder does not show it. It saves
    /// the frame in reference slot 3 before the color transform, so the patches add samples in the coded color space: XYB for a lossy
    /// image, the original color for a lossless image. A reference-only frame has no passes,
    /// no origin, no blending and no animation fields, and it is never the last frame.
    /// </remarks>
    private void WritePatchFrameHeader(Size size, int groupSizeShift, ReadOnlySpan<uint> sectionSizes, Span<byte> output)
    {
        this.WriteBits(1, 0, output); // Explicit frame fields.
        this.WriteBits(2, 2, output); // Reference-only frame.
        this.WriteBits(1, 1, output); // Modular encoding.
        this.WriteBits(2, 0, output); // U64 zero: no frame feature flags.

        if (!this.usesXyb)
        {
            this.WriteBits(1, 0, output); // Original-color samples do not use JPEG YCbCr.
        }

        this.WriteBits(2, 0, output); // Full-resolution color.

        for (int i = this.colorComponents; i < this.componentCount; i++)
        {
            this.WriteBits(2, 0, output); // No additional reduction beyond the channel's declared dimension shift.
        }

        this.WriteBits(2, (uint)groupSizeShift, output);

        // A frame with the image size needs no custom size. The size uses the U32 alternatives of the frame size fields.
        bool customSize = size != this.size;
        this.WriteBits(1, customSize ? 1U : 0U, output);
        if (customSize)
        {
            this.WriteU32((uint)size.Width, (8, 0), (11, 256), (14, 2304), (30, 18688), output);
            this.WriteU32((uint)size.Height, (8, 0), (11, 256), (14, 2304), (30, 18688), output);
        }

        this.WriteBits(2, JxlPatchDictionaryEncoder.ReferenceSlot, output);
        this.WriteBits(1, 1, output); // Save the samples before the color transform.
        this.WriteBits(2, 0, output); // Empty frame name.

        // A modular frame has no Gaborish and no EPF iterations. The patch frame has one pass and keeps the natural order.
        this.WriteFrameHeaderEnd(false, 0, sectionSizes, sectionSizes.Length, [], output);
    }

    /// <summary>
    /// Writes the header of the LF frame of a progressive VarDCT frame and its section lengths.
    /// </summary>
    /// <param name="layout">The group layout of the LF frame.</param>
    /// <param name="sectionSizes">The byte lengths of the sections, in the order of the frame data.</param>
    /// <param name="groupOrder">The center-first group order of the LF frame.</param>
    /// <param name="output">The retained output buffer.</param>
    /// <remarks>
    /// The frame is a modular frame of the LF type with LF level 1 (ISO/IEC 18181-1, FrameHeader). Its size is the image size divided by
    /// 8, so it has no size fields. The decoder does not show it. It keeps the frame before the color transform as the DC of the next
    /// frame. An LF frame has no feature flags, no crop, no blending and no animation fields, and it is never the last frame. It has the
    /// progressive passes of the image. An image with an LF frame has XYB colors and no extra channels.
    /// </remarks>
    private void WriteLfFrameHeader(in FrameLayout layout, ReadOnlySpan<uint> sectionSizes, ReadOnlySpan<int> groupOrder, Span<byte> output)
    {
        this.WriteBits(1, 0, output); // Explicit frame fields.
        this.WriteBits(2, 1, output); // LF frame.
        this.WriteBits(1, 1, output); // Modular encoding.
        this.WriteBits(2, 0, output); // U64 zero: no frame feature flags.
        this.WriteBits(2, 0, output); // Full-resolution color.
        this.WriteBits(2, (uint)layout.GroupSizeShift, output);
        this.WritePasses(output);
        this.WriteBits(2, 0, output); // LF level 1, coded as the level minus one.
        this.WriteBits(2, 0, output); // Empty frame name.

        // The LF frame has no Gaborish and no EPF iterations.
        this.WriteFrameHeaderEnd(false, 0, sectionSizes, 2 + layout.DcGroupCount, groupOrder, output);
    }

    /// <summary>
    /// Selects the shortest applicable U32 alternative and writes its offset-relative payload.
    /// </summary>
    /// <param name="value">The validated value to encode.</param>
    /// <param name="first">The first alternative's payload width and value offset.</param>
    /// <param name="second">The second alternative's payload width and value offset.</param>
    /// <param name="third">The third alternative's payload width and value offset.</param>
    /// <param name="fourth">The final alternative's payload width and value offset.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteU32(
        uint value,
        (int Bits, uint Offset) first,
        (int Bits, uint Offset) second,
        (int Bits, uint Offset) third,
        (int Bits, uint Offset) fourth,
        Span<byte> output)
    {
        // Intervals can overlap. The first matching interval determines the selector.
        // The lower bound prevents unsigned subtraction from wrapping. A 64-bit shift handles a 32-bit payload.
        uint selector;
        (int Bits, uint Offset) selected;

        if (value >= first.Offset && value - first.Offset < (1UL << first.Bits))
        {
            selector = 0;
            selected = first;
        }
        else if (value >= second.Offset && value - second.Offset < (1UL << second.Bits))
        {
            selector = 1;
            selected = second;
        }
        else if (value >= third.Offset && value - third.Offset < (1UL << third.Bits))
        {
            selector = 2;
            selected = third;
        }
        else
        {
            selector = 3;
            selected = fourth;
        }

        this.WriteBits(2, selector, output);
        this.WriteBits(selected.Bits, value - selected.Offset, output);
    }

    /// <summary>
    /// Appends a field of at most 32 bits to the least-significant-bit-first reservoir.
    /// </summary>
    /// <param name="count">The validated field width, including zero for an implicit value.</param>
    /// <param name="value">The field value with all bits above its width clear.</param>
    /// <param name="output">The retained output buffer.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteBits(int count, uint value, Span<byte> output)
    {
        // Fewer than 32 bits remain between calls. One more 32-bit field therefore fits in the 64-bit reservoir.
        this.bits |= (ulong)value << this.pendingBits;
        this.pendingBits += count;

        if (this.pendingBits >= 32)
        {
            if (this.bufferedBytes > output.Length - sizeof(uint))
            {
                this.outputStream.Write(output[..this.bufferedBytes]);
                this.bufferedBytes = 0;
            }

            BinaryPrimitives.WriteUInt32LittleEndian(output[this.bufferedBytes..], (uint)this.bits);
            this.bufferedBytes += sizeof(uint);
            this.bits >>= 32;
            this.pendingBits -= 32;
        }
    }

    /// <summary>
    /// Pads the current section through a byte boundary and writes its complete buffered bytes without closing the stream.
    /// </summary>
    /// <param name="output">The retained output buffer.</param>
    private void FlushBits(Span<byte> output)
    {
        this.WriteBits((-this.pendingBits) & 7, 0, output);

        while (this.pendingBits != 0)
        {
            if (this.bufferedBytes == output.Length)
            {
                this.outputStream.Write(output);
                this.bufferedBytes = 0;
            }

            output[this.bufferedBytes++] = (byte)this.bits;
            this.bits >>= 8;
            this.pendingBits -= 8;
        }

        if (this.bufferedBytes != 0)
        {
            this.outputStream.Write(output[..this.bufferedBytes]);
            this.bufferedBytes = 0;
        }
    }

    /// <summary>
    /// Borrows one row of the group plane of a component of a fast lossless frame.
    /// </summary>
    /// <param name="component">The validated component index.</param>
    /// <param name="y">The validated row coordinate within the group.</param>
    /// <returns>The signed samples of that component row.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Span<int> GetComponentRow(int component, int y) => this.sampleRegion.DangerousGetRowSpan((component * this.groupHeight) + y);
}
