// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Jxl;

/// <summary>
/// Encodes images in JPEG XL format.
/// </summary>
public sealed class JxlEncoder : AlphaAwareImageEncoder
{
    /// <summary>
    /// The optional sample precision selected by the caller.
    /// </summary>
    private JxlBitDepth? bitDepth;

    /// <summary>
    /// The optional color model selected by the caller.
    /// </summary>
    private JxlColorType? colorType;

    /// <summary>
    /// The selected lossy reconstruction distance, or zero for lossless modular coding.
    /// </summary>
    private float distance;

    /// <summary>
    /// The selected encoding effort, as the effort scale of libjxl.
    /// </summary>
    private int effort = 7;

    /// <summary>
    /// The supplied extra channels in encoded order.
    /// </summary>
    private IReadOnlyList<JxlExtraChannel> extraChannels = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="JxlEncoder"/> class.
    /// </summary>
    /// <remarks>
    /// The default <see cref="AlphaAwareImageEncoder.TransparentColorMode"/> is <see cref="TransparentColorMode.Clear"/>. Lossless output
    /// then sets the color of fully transparent pixels to zero. Lossy output with unassociated alpha replaces it with a smooth color from
    /// the nearby pixels, which compresses better. Lossy output with associated alpha sets it to zero.
    /// </remarks>
    public JxlEncoder()

        // Transparent colors are cleared by default for better compression, as in the WebP encoder.
        : base(TransparentColorMode.Clear)
    {
    }

    /// <summary>
    /// Gets the output color model. When null, the encoder uses the image's JPEG XL metadata.
    /// XYB metadata selects RGB output for a lossless replacement. Explicit XYB selects the coding transform
    /// and retains the original compact color description or ICC profile. It requires a positive <see cref="Distance"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a JPEG XL color type.</exception>
    public JxlColorType? ColorType
    {
        get => this.colorType;
        init
        {
            if (value.HasValue)
            {
                Guard.MustBeBetweenOrEqualTo((byte)value.Value, (byte)JxlColorType.Rgb, (byte)JxlColorType.Other, nameof(value));
            }

            this.colorType = value;
        }
    }

    /// <summary>
    /// Gets the reconstruction distance from zero through 25. Zero uses lossless modular coding.
    /// Positive values use VarDCT compression with XYB color. The default is zero.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The distance is outside the supported interval.</exception>
    public float Distance
    {
        get => this.distance;
        init
        {
            Guard.MustBeBetweenOrEqualTo(value, 0F, 25F, nameof(value));

            this.distance = value;
        }
    }

    /// <summary>
    /// Gets the encoding effort from 1 through 10, on the effort scale of libjxl. A higher effort writes smaller files and takes more time.
    /// The default is 7.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The effort is outside the supported interval.</exception>
    public int Effort
    {
        get => this.effort;
        init
        {
            Guard.MustBeBetweenOrEqualTo(value, 1, 10, nameof(value));

            this.effort = value;
        }
    }

    /// <summary>
    /// Gets the number of sequence plays. Zero repeats indefinitely. When null, the encoder uses the image metadata.
    /// </summary>
    public uint? RepeatCount { get; init; }

    /// <summary>
    /// Gets a value indicating whether to write progressive passes.
    /// Lossy output uses three passes with increasing color detail. A progressive 1:8 image comes before these passes when the image
    /// has no extra channels, the frame has no resampling, and the frame covers the whole image.
    /// Lossless output uses two passes. Integer colors with sufficient precision first appear at half resolution.
    /// </summary>
    public bool Progressive { get; init; }

    /// <summary>
    /// Gets a value indicating whether to write a frame index box. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The frame index lists the first frame and each keyframe. A keyframe and the frames after it do not use a frame before the keyframe.
    /// A decoder can start at a listed frame to seek in an animation. The encoder writes the index only when it lists a keyframe.
    /// The index requires the container format.
    /// </para>
    /// <para>
    /// At effort 1, the index turns off the fast lossless mode. The encoder then uses the effort 2 lossless mode.
    /// </para>
    /// </remarks>
    public bool WriteFrameIndex { get; init; }

    /// <summary>
    /// Gets the main color sample precision. When null, the encoder uses the image's JPEG XL metadata.
    /// Extra channels retain the precision in their channel metadata.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is an uninitialized sample layout.</exception>
    public JxlBitDepth? BitDepth
    {
        get => this.bitDepth;
        init
        {
            // Constructed layouts are validated by JxlBitDepth. Its default struct value still has zero precision.
            if (value.HasValue)
            {
                Guard.MustBeGreaterThan(value.Value.BitsPerSample, (byte)0, nameof(value));
            }

            this.bitDepth = value;
        }
    }

    /// <summary>
    /// Gets the supplied extra channels in encoded order. The default is an empty list.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The first supplied alpha channel replaces pixel-derived transparency.
    /// The first supplied black channel replaces the black component derived through the image's CMYK profile.
    /// Other supplied channels retain their list order. Pixel-derived alpha and black channels follow when no supplied channel replaces them.
    /// </para>
    /// <para>
    /// A spot-color channel applies its contribution to the supplied image color pixels during decoding.
    /// The caller owns all sample buffers and must keep them available until encoding completes.
    /// Later changes to the list supplied to this property do not change the encoder's channel list.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException">The channel list is null.</exception>
    /// <exception cref="ArgumentException">The channel list contains a null channel.</exception>
    public IReadOnlyList<JxlExtraChannel> ExtraChannels
    {
        get => this.extraChannels;
        init
        {
            Guard.NotNull(value, nameof(value));

            // Keep the configured channel order stable, as with HEIF's layer list. Channels retain
            // references to caller-owned sample buffers; this setup copy does not copy their samples.
            JxlExtraChannel[] copy = new JxlExtraChannel[value.Count];

            for (int i = 0; i < copy.Length; i++)
            {
                copy[i] = value[i] ?? throw new ArgumentException("The extra channels cannot contain a null channel.", nameof(value));
            }

            this.extraChannels = Array.AsReadOnly(copy);
        }
    }

    /// <inheritdoc/>
    protected override void Encode<TPixel>(Image<TPixel> image, Stream stream, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using JxlEncoderCore encoder = new(this, image, stream);
        encoder.Encode(image, cancellationToken);
    }
}
