// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Compression;

namespace SixLabors.ImageSharp.Formats.Webp;

/// <summary>
/// Constants used for encoding and decoding VP8 and VP8L bitstreams.
/// </summary>
internal static class WebpConstants
{
    /// <summary>
    /// The list of file extensions that equate to Webp.
    /// </summary>
    public static readonly IEnumerable<string> FileExtensions = ["webp"];

    /// <summary>
    /// The list of mimetypes that equate to a jpeg.
    /// </summary>
    public static readonly IEnumerable<string> MimeTypes = ["image/webp"];

    /// <summary>
    /// Signature which identifies a VP8 header.
    /// </summary>
    public static readonly byte[] Vp8HeaderMagicBytes =
    [
        0x9D,
        0x01,
        0x2A
    ];

    /// <summary>
    /// Signature byte which identifies a VP8L header.
    /// </summary>
    public const byte Vp8LHeaderMagicByte = 0x2F;

    /// <summary>
    /// The header bytes identifying RIFF file.
    /// </summary>
    public static readonly byte[] RiffFourCc =
    [
        0x52, // R
        0x49, // I
        0x46, // F
        0x46 // F
    ];

    /// <summary>
    /// The header bytes identifying a Webp.
    /// </summary>
    public static readonly byte[] WebpHeader =
    [
        0x57, // W
        0x45, // E
        0x42, // B
        0x50 // P
    ];

    /// <summary>
    /// The header bytes identifying a Webp.
    /// </summary>
    public const string WebpFourCc = "WEBP";

    /// <summary>
    /// 3 bits reserved for version.
    /// </summary>
    public const int Vp8LVersionBits = 3;

    /// <summary>
    /// Bits for width and height infos of a VPL8 image.
    /// </summary>
    public const int Vp8LImageSizeBits = 14;

    /// <summary>
    /// Size of the frame header within VP8 data.
    /// </summary>
    public const int Vp8FrameHeaderSize = 10;

    /// <summary>
    /// Size of a chunk header.
    /// </summary>
    public const int ChunkHeaderSize = 8;

    /// <summary>
    /// Size of the RIFF header ("RIFFnnnnWEBP").
    /// </summary>
    public const int RiffHeaderSize = 12;

    /// <summary>
    /// Size of a chunk tag (e.g. "VP8L").
    /// </summary>
    public const int TagSize = 4;

    /// <summary>
    /// The Vp8L version 0.
    /// </summary>
    public const int Vp8LVersion = 0;

    /// <summary>
    /// Maximum number of histogram images (sub-blocks).
    /// </summary>
    public const int MaxHuffImageSize = 2600;

    /// <summary>
    /// Minimum number of Huffman bits.
    /// </summary>
    public const int MinHuffmanBits = 2;

    /// <summary>
    /// Maximum number of Huffman bits.
    /// </summary>
    public const int MaxHuffmanBits = 9;

    /// <summary>
    /// The maximum number of colors for a paletted images.
    /// </summary>
    public const int MaxPaletteSize = 256;

    /// <summary>
    /// Maximum number of color cache bits is 10.
    /// </summary>
    public const int MaxColorCacheBits = 10;

    /// <summary>
    /// The maximum number of allowed transforms in a VP8L bitstream.
    /// </summary>
    public const int MaxNumberOfTransforms = 4;

    /// <summary>
    /// Maximum value of transformBits in VP8LEncoder.
    /// </summary>
    public const int MaxTransformBits = 6;

    /// <summary>
    /// The bit to be written when next data to be read is a transform.
    /// </summary>
    public const int TransformPresent = 1;

    /// <summary>
    /// The maximum allowed width or height of a webp image.
    /// </summary>
    public const int MaxDimension = 16383;

    /// <summary>
    /// The maximum length of a VP8L prefix code. Code length codes 0 to 15 give the length directly. See the WebP Lossless Bitstream Specification,
    /// section 6.2.1: https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </summary>
    public const int MaxAllowedCodeLength = HuffmanTableBuilder.MaximumCodeLength;

    /// <summary>
    /// The code length that code length code 16 repeats when no non-zero code length comes before it. See the WebP Lossless Bitstream Specification,
    /// section 6.2.1: https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </summary>
    public const int DefaultCodeLength = 8;

    /// <summary>
    /// The number of prefix codes in each VP8L prefix code group. See the WebP Lossless Bitstream Specification, section 6.2.2:
    /// https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </summary>
    public const int HuffmanCodesPerMetaCode = 5;

    /// <summary>
    /// The opaque black ARGB value. Predictor mode 0 of the VP8L predictor transform predicts this value. See the WebP Lossless Bitstream Specification,
    /// section 4.1: https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </summary>
    public const uint ArgbBlack = 0xff000000;

    /// <summary>
    /// The number of rows that the VP8L decoder transforms in one batch.
    /// </summary>
    public const int NumArgbCacheRows = 16;

    /// <summary>
    /// The number of literal codes of one 8-bit channel in a VP8L prefix code. See the WebP Lossless Bitstream Specification, section 6.2.1:
    /// https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </summary>
    public const int NumLiteralCodes = 256;

    /// <summary>
    /// The number of LZ77 length prefix codes in the green alphabet of a VP8L prefix code group. See the WebP Lossless Bitstream Specification,
    /// section 5.2.2: https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </summary>
    public const int NumLengthCodes = 24;

    /// <summary>
    /// The number of LZ77 distance prefix codes in a VP8L prefix code group. See the WebP Lossless Bitstream Specification, section 5.2.2:
    /// https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </summary>
    public const int NumDistanceCodes = 40;

    /// <summary>
    /// The number of code length codes of a VP8L normal code length code. See the WebP Lossless Bitstream Specification, section 6.2.1:
    /// https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </summary>
    public const int CodeLengthCodes = 19;

    /// <summary>
    /// The number of index bits of the root lookup table of the VP8L code length code.
    /// </summary>
    public const int LengthTableBits = 7;

    /// <summary>
    /// The number of code length codes that give a code length directly. These are the codes 0 to 15. See the WebP Lossless Bitstream Specification,
    /// section 6.2.1: https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </summary>
    public const uint CodeLengthLiterals = 16;

    /// <summary>
    /// The code length code that repeats the previous non-zero code length. See the WebP Lossless Bitstream Specification, section 6.2.1:
    /// https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </summary>
    public const int CodeLengthRepeatCode = 16;

    /// <summary>
    /// The number of extra bits of the code length codes 16, 17 and 18. See the WebP Lossless Bitstream Specification, section 6.2.1:
    /// https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </summary>
    public static readonly int[] CodeLengthExtraBits = [2, 3, 7];

    /// <summary>
    /// The smallest repeat count of the code length codes 16, 17 and 18. The decoder adds the value of the extra bits to it.
    /// See the WebP Lossless Bitstream Specification, section 6.2.1: https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </summary>
    public static readonly int[] CodeLengthRepeatOffsets = [3, 3, 11];

    /// <summary>
    /// The alphabet size of each of the five prefix codes in a VP8L prefix code group: green with lengths, red, blue, alpha and distance.
    /// The green size does not include the color cache. See the WebP Lossless Bitstream Specification, section 6.2.1:
    /// https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </summary>
    public static readonly int[] AlphabetSize =
    [
        NumLiteralCodes + NumLengthCodes,
        NumLiteralCodes, NumLiteralCodes, NumLiteralCodes,
        NumDistanceCodes
    ];

    /// <summary>
    /// The number of macroblock segments in a VP8 frame. See RFC 6386, section 9.3: https://www.rfc-editor.org/rfc/rfc6386#section-9.3.
    /// </summary>
    public const int NumMbSegments = 4;

    /// <summary>
    /// The maximum number of DCT token partitions in a VP8 frame. See RFC 6386, section 9.5: https://www.rfc-editor.org/rfc/rfc6386#section-9.5.
    /// </summary>
    public const int MaxNumPartitions = 8;

    /// <summary>
    /// The number of block types of the VP8 DCT token probabilities. See RFC 6386, section 13.3: https://www.rfc-editor.org/rfc/rfc6386#section-13.3.
    /// </summary>
    public const int NumTypes = 4;

    /// <summary>
    /// The number of coefficient bands of the VP8 DCT token probabilities. See RFC 6386, section 13.3: https://www.rfc-editor.org/rfc/rfc6386#section-13.3.
    /// </summary>
    public const int NumBands = 8;

    /// <summary>
    /// The number of probabilities of the VP8 DCT token tree. It is one less than the 12 tokens. See RFC 6386, section 13.3:
    /// https://www.rfc-editor.org/rfc/rfc6386#section-13.3.
    /// </summary>
    public const int NumProbas = 11;

    /// <summary>
    /// The number of 16x16 luma intra modes and of chroma intra modes. See RFC 6386, sections 11.2 and 11.4:
    /// https://www.rfc-editor.org/rfc/rfc6386#section-11.2.
    /// </summary>
    public const int NumPredModes = 4;

    /// <summary>
    /// The number of 4x4 luma intra modes. See RFC 6386, section 11.2: https://www.rfc-editor.org/rfc/rfc6386#section-11.2.
    /// </summary>
    public const int NumBModes = 10;

    /// <summary>
    /// The number of contexts of the VP8 DCT token probabilities. See RFC 6386, section 13.3: https://www.rfc-editor.org/rfc/rfc6386#section-13.3.
    /// </summary>
    public const int NumCtx = 3;

    /// <summary>
    /// The largest coefficient level that has its own entry in the level cost tables of the encoder. Larger levels use the cost of this level.
    /// </summary>
    public const int MaxVariableLevel = 67;

    /// <summary>
    /// The largest number of non-zero AC levels for which the encoder treats a 16x16 luma area as flat.
    /// </summary>
    public const int FlatnessLimitI16 = 0;

    /// <summary>
    /// The largest number of non-zero AC levels for which the encoder treats a chroma area as flat.
    /// </summary>
    public const int FlatnessLimitIUv = 2;

    /// <summary>
    /// The largest number of non-zero AC levels for which the encoder treats a 4x4 luma block as flat.
    /// </summary>
    public const int FlatnessLimitI4 = 3;

    /// <summary>
    /// The rate penalty for each block that the encoder adds to a mode other than mode 0 on a flat area.
    /// </summary>
    public const int FlatnessPenality = 140;

    /// <summary>
    /// The row stride in bytes of the work buffers of the VP8 encoder and decoder.
    /// </summary>
    public const int Bps = 32;

    /// <summary>
    /// The gamma exponent of the linear-light chroma downsampling of the encoder. It compensates for the loss of resolution in chroma subsampling.
    /// </summary>
    public const double Gamma = 0.80d;

    /// <summary>
    /// The number of fixed-point bits of the linear-light values of the chroma downsampling.
    /// </summary>
    public const int GammaFix = 12; // Fixed-point precision for linear values.

    /// <summary>
    /// The largest linear-light value of the chroma downsampling. It is the largest value with <see cref="GammaFix"/> bits.
    /// </summary>
    public const int GammaScale = (1 << GammaFix) - 1;

    /// <summary>
    /// The number of fractional bits of the interpolation in the linear-to-gamma table.
    /// </summary>
    public const int GammaTabFix = 7; // Fixed-point fractional bits precision.

    /// <summary>
    /// The number of intervals of the linear-to-gamma table. The table has one more entry than this value.
    /// </summary>
    public const int GammaTabSize = 1 << (GammaFix - GammaTabFix);

    /// <summary>
    /// The fixed-point value of 1 with <see cref="GammaTabFix"/> fractional bits.
    /// </summary>
    public const int GammaTabScale = 1 << GammaTabFix;

    /// <summary>
    /// The rounding term that the encoder adds before it removes the <see cref="GammaTabFix"/> fractional bits. It is half of <see cref="GammaTabScale"/>.
    /// </summary>
    public const int GammaTabRounder = GammaTabScale >> 1;

    /// <summary>
    /// The number of fractional bits of the reciprocal alpha sums of the chroma downsampling.
    /// </summary>
    public const int AlphaFix = 19;

    /// <summary>
    /// 8b of precision for susceptibilities.
    /// </summary>
    public const int MaxAlpha = 255;

    /// <summary>
    /// Scaling factor for alpha.
    /// </summary>
    public const int AlphaScale = 2 * MaxAlpha;

    /// <summary>
    /// Neutral value for susceptibility.
    /// </summary>
    public const int QuantEncMidAlpha = 64;

    /// <summary>
    /// Lowest usable value for susceptibility.
    /// </summary>
    public const int QuantEncMinAlpha = 30;

    /// <summary>
    /// Higher meaningful value for susceptibility.
    /// </summary>
    public const int QuantEncMaxAlpha = 100;

    /// <summary>
    /// Scaling constant between the sns (Spatial Noise Shaping) value and the QP power-law modulation. Must be strictly less than 1.
    /// </summary>
    public const double SnsToDq = 0.9;

    /// <summary>
    /// The largest chroma AC quantizer delta that the encoder derives from the chroma susceptibility.
    /// </summary>
    public const int QuantEncMaxDqUv = 6;

    /// <summary>
    /// The smallest chroma AC quantizer delta that the encoder derives from the chroma susceptibility.
    /// </summary>
    public const int QuantEncMinDqUv = -4;

    /// <summary>
    /// The number of fractional bits of the fixed-point reciprocal quantizer steps of the encoder.
    /// </summary>
    public const int QFix = 17;

    /// <summary>
    /// The number of edge step entries for each sharpness in the loop filter level table of the encoder. Larger steps use the last entry.
    /// </summary>
    public const int MaxDelzaSize = 64;

    /// <summary>
    /// Very small filter-strength values have close to no visual effect. So we can
    /// save a little decoding-CPU by turning filtering off for these.
    /// </summary>
    public const int FilterStrengthCutoff = 2;

    /// <summary>
    /// Max size of mode partition.
    /// </summary>
    public const int Vp8MaxPartition0Size = 1 << 19;

    /// <summary>
    /// The cost of each chroma intra mode in 1/256 bits. The costs come from the fixed key frame mode probabilities of RFC 6386, section 11.4:
    /// https://www.rfc-editor.org/rfc/rfc6386#section-11.4.
    /// </summary>
    public static readonly short[] Vp8FixedCostsUv = [302, 984, 439, 642];

    /// <summary>
    /// The cost of each 16x16 luma intra mode in 1/256 bits. The costs come from the fixed key frame mode probabilities of RFC 6386, section 11.2:
    /// https://www.rfc-editor.org/rfc/rfc6386#section-11.2.
    /// </summary>
    public static readonly short[] Vp8FixedCostsI16 = [663, 919, 872, 919];

    /// <summary>
    /// Distortion multiplier (equivalent of lambda).
    /// </summary>
    public const int RdDistoMult = 256;

    /// <summary>
    /// How many extra lines are needed on the MB boundary for caching, given a filtering level.
    /// Simple filter(1):  up to 2 luma samples are read and 1 is written.
    /// Complex filter(2): up to 4 luma samples are read and 3 are written. Same for U/V, so it's 8 samples total (because of the 2x upsampling).
    /// </summary>
    public static readonly byte[] FilterExtraRows = [0, 2, 8];

    /// <summary>
    /// Gets the band of each coefficient position, plus one entry for the position after the last coefficient. See RFC 6386, section 13.3.
    /// </summary>
    /// <remarks>
    /// The data comes from the static data of the assembly, so a read is one load from a fixed address and the property allocates nothing.
    /// </remarks>
    public static ReadOnlySpan<byte> Vp8EncBands => [0, 1, 2, 3, 6, 4, 5, 6, 6, 6, 6, 6, 6, 6, 6, 7, 0];

    /// <summary>
    /// Gets the offset of each of the 16 luma 4x4 blocks in a work buffer with a stride of <see cref="Bps"/>, in raster order.
    /// </summary>
    public static ReadOnlySpan<short> Scan =>
    [
        0 + (0 * Bps), 4 + (0 * Bps), 8 + (0 * Bps), 12 + (0 * Bps),
        0 + (4 * Bps), 4 + (4 * Bps), 8 + (4 * Bps), 12 + (4 * Bps),
        0 + (8 * Bps), 4 + (8 * Bps), 8 + (8 * Bps), 12 + (8 * Bps),
        0 + (12 * Bps), 4 + (12 * Bps), 8 + (12 * Bps), 12 + (12 * Bps)
    ];

    /// <summary>
    /// Gets the probabilities of the extra bits of the DCT_CAT3 token. See RFC 6386, section 13.2.
    /// </summary>
    public static ReadOnlySpan<byte> Cat3 => [173, 148, 140];

    /// <summary>
    /// Gets the probabilities of the extra bits of the DCT_CAT4 token. See RFC 6386, section 13.2.
    /// </summary>
    public static ReadOnlySpan<byte> Cat4 => [176, 155, 140, 135];

    /// <summary>
    /// Gets the probabilities of the extra bits of the DCT_CAT5 token. See RFC 6386, section 13.2.
    /// </summary>
    public static ReadOnlySpan<byte> Cat5 => [180, 157, 141, 134, 130];

    /// <summary>
    /// Gets the probabilities of the extra bits of the DCT_CAT6 token. See RFC 6386, section 13.2.
    /// </summary>
    public static ReadOnlySpan<byte> Cat6 => [254, 254, 243, 230, 196, 177, 153, 140, 133, 130, 129];

    /// <summary>
    /// Gets the raster position of each coefficient in token order. See RFC 6386, section 13.
    /// </summary>
    public static ReadOnlySpan<byte> Zigzag => [0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15];

    /// <summary>
    /// Gets the coding tree of the 4x4 luma intra modes. It has the shape of the subblock mode tree of RFC 6386, section 11.2:
    /// https://www.rfc-editor.org/rfc/rfc6386#section-11.2.
    /// </summary>
    /// <remarks>
    /// A positive entry i is the next node. Its two children are at 2 * i and 2 * i + 1, and its probability has index i. A zero or negative entry is a
    /// leaf that holds the negated mode.
    /// </remarks>
    public static ReadOnlySpan<sbyte> YModesIntra4 =>
    [
        -0, 1,
        -1, 2,
        -2, 3,
        4, 6,
        -3, 5,
        -4, -5,
        -6, 7,
        -7, 8,
        -8, -9
    ];
}
