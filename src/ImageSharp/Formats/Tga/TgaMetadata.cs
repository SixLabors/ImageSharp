// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Tga;

/// <summary>
/// Provides TGA specific metadata information for the image.
/// </summary>
public class TgaMetadata : IFormatMetadata<TgaMetadata>
{
    private byte alphaChannelBits;
    private ReadOnlyMemory<Color>? colorTable;

    /// <summary>
    /// Initializes a new instance of the <see cref="TgaMetadata"/> class.
    /// </summary>
    public TgaMetadata()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TgaMetadata"/> class.
    /// </summary>
    /// <param name="other">The metadata to create an instance from.</param>
    private TgaMetadata(TgaMetadata other)
    {
        this.BitsPerPixel = other.BitsPerPixel;
        this.AlphaChannelBits = other.AlphaChannelBits;
        this.ColorMapFirstEntryIndex = other.ColorMapFirstEntryIndex;
        this.ColorMapEntryBitDepth = other.ColorMapEntryBitDepth;
        this.Compression = other.Compression;

        if (other.ColorTable?.Length > 0)
        {
            this.ColorTable = other.ColorTable.Value.ToArray();
        }
    }

    /// <summary>
    /// Gets or sets the number of bits per pixel.
    /// </summary>
    public TgaBitsPerPixel BitsPerPixel { get; set; } = TgaBitsPerPixel.Bit24;

    /// <summary>
    /// Gets or sets the number of alpha bits per pixel.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is greater than 15.</exception>
    public byte AlphaChannelBits
    {
        get => this.alphaChannelBits;
        set
        {
            // Bits 3-0 of the image descriptor store the attribute bits, so the value fits in 4 bits. See the Truevision
            // TGA File Format Specification, Version 2.0, field 5.6 (src/ImageSharp/Formats/Tga/TGA_Specification.pdf,
            // page 11).
            Guard.MustBeLessThanOrEqualTo(value, (byte)15, nameof(value));

            this.alphaChannelBits = value;
        }
    }

    /// <summary>
    /// Gets or sets the first index represented by <see cref="ColorTable"/>.
    /// </summary>
    public ushort ColorMapFirstEntryIndex { get; set; }

    /// <summary>
    /// Gets or sets the bit depth of each color map entry.
    /// </summary>
    public byte ColorMapEntryBitDepth { get; set; }

    /// <summary>
    /// Gets or sets the color table, if any.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The color table has more than 65535 entries.</exception>
    public ReadOnlyMemory<Color>? ColorTable
    {
        get => this.colorTable;
        set
        {
            if (value.HasValue)
            {
                // The color map length is a 2-byte field. See the Truevision TGA File Format Specification, Version 2.0,
                // field 4.2 (src/ImageSharp/Formats/Tga/TGA_Specification.pdf, page 10).
                Guard.MustBeLessThanOrEqualTo(value.Value.Length, ushort.MaxValue, nameof(value));
            }

            this.colorTable = value;
        }
    }

    /// <summary>
    /// Gets or sets the compression of the pixel data.
    /// </summary>
    public TgaCompression Compression { get; set; } = TgaCompression.RunLength;

    /// <inheritdoc/>
    public static TgaMetadata FromFormatConnectingMetadata(FormatConnectingMetadata metadata)
    {
        // TODO: AlphaChannelBits is not used during encoding.
        int bpp = metadata.PixelTypeInfo.BitsPerPixel;
        return bpp switch
        {
            <= 8 => new TgaMetadata { BitsPerPixel = TgaBitsPerPixel.Bit8 },
            15 when metadata.PixelTypeInfo.AlphaRepresentation == PixelAlphaRepresentation.None => new TgaMetadata { BitsPerPixel = TgaBitsPerPixel.Bit15 },
            <= 16 => new TgaMetadata { BitsPerPixel = TgaBitsPerPixel.Bit16 },
            <= 24 => new TgaMetadata { BitsPerPixel = TgaBitsPerPixel.Bit24 },
            _ => new TgaMetadata { BitsPerPixel = TgaBitsPerPixel.Bit32 }
        };
    }

    /// <inheritdoc/>
    public PixelTypeInfo GetPixelTypeInfo()
    {
        int bpp = (int)this.BitsPerPixel;

        if (this.ColorTable.HasValue)
        {
            return new PixelTypeInfo(bpp)
            {
                ComponentInfo = PixelComponentInfo.Create(1, bpp, bpp),
                ColorType = PixelColorType.Indexed,
                AlphaRepresentation = PixelAlphaRepresentation.None
            };
        }

        // True-color TGA stores blue first. Report each component in storage order.
        PixelComponentInfo info;
        PixelColorType color;
        PixelAlphaRepresentation alpha;
        switch (this.BitsPerPixel)
        {
            case TgaBitsPerPixel.Bit8:
                info = PixelComponentInfo.Create(1, bpp, 8);
                color = PixelColorType.Luminance;
                alpha = PixelAlphaRepresentation.None;
                break;
            case TgaBitsPerPixel.Bit15:
                // The header counts only the three color fields. The high bit of the word is unused.
                info = PixelComponentInfo.Create(3, bpp, 5, 5, 5);
                color = PixelColorType.BGR;
                alpha = PixelAlphaRepresentation.None;
                break;
            case TgaBitsPerPixel.Bit16:
                info = PixelComponentInfo.Create(4, bpp, 5, 5, 5, 1);
                color = PixelColorType.BGR | PixelColorType.Alpha;
                alpha = PixelAlphaRepresentation.Unassociated;
                break;
            case TgaBitsPerPixel.Bit24:
                info = PixelComponentInfo.Create(3, bpp, 8, 8, 8);
                color = PixelColorType.BGR;
                alpha = PixelAlphaRepresentation.None;
                break;
            case TgaBitsPerPixel.Bit32 or _:
                info = PixelComponentInfo.Create(4, bpp, 8, 8, 8, 8);
                color = PixelColorType.BGR | PixelColorType.Alpha;
                alpha = PixelAlphaRepresentation.Unassociated;
                break;
        }

        return new PixelTypeInfo(bpp)
        {
            AlphaRepresentation = alpha,
            ComponentInfo = info,
            ColorType = color
        };
    }

    /// <inheritdoc/>
    public FormatConnectingMetadata ToFormatConnectingMetadata()
        => new()
        {
            PixelTypeInfo = this.GetPixelTypeInfo()
        };

    /// <inheritdoc/>
    public void AfterImageApply<TPixel>(Image<TPixel> destination, Matrix4x4 matrix)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        this.ColorTable = null;
        this.ColorMapFirstEntryIndex = 0;
        this.ColorMapEntryBitDepth = 0;
    }

    /// <inheritdoc/>
    IDeepCloneable IDeepCloneable.DeepClone() => this.DeepClone();

    /// <inheritdoc/>
    public TgaMetadata DeepClone() => new(this);
}
