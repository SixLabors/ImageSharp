// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.PixelFormats.Operations;

namespace SixLabors.ImageSharp;

/// <summary>
/// Represents a color that you can convert to different pixel formats.
/// </summary>
/// <remarks>
/// <para>
/// APIs use this type for color parameters, including brush and pen colors, background colors, and padding colors.
/// The consuming operation converts the color to its destination pixel format.
/// The color keeps the original pixel precision until you request a conversion.
/// </para>
/// <para>
/// The layout of a color can differ from the layout of the original pixel.
/// Do not serialize or marshal this structure as pixel data.
/// To query its components, first convert it to a specific pixel format with <see cref="ToPixel{TPixel}(Configuration)"/>.
/// </para>
/// <para>
/// Pixel-buffer interop and bulk pixel conversion operate on pixel types directly.
/// <see cref="Image.WrapMemory{TPixel}(Memory{TPixel}, int, int)"/> wraps existing compatible pixel memory without copying the pixel data.
/// <see cref="PixelOperations{TPixel}.From{TPixelSource}(Configuration, ReadOnlySpan{TPixelSource}, Span{TPixel})"/>
/// converts pixel buffers between pixel formats without converting each pixel through <see cref="Color"/>.
/// </para>
/// </remarks>
public readonly partial struct Color : IEquatable<Color>
{
    // All built-in pixels fit in 16 bytes. Keep their original bits, including padding
    // and floating-point values. A larger custom pixel stays in its typed holder.
    private readonly Vector128<byte> data;
    private readonly Pixel? pixel;
    private readonly float? opacity;

    /// <summary>
    /// Initializes a new instance of the <see cref="Color"/> struct.
    /// </summary>
    /// <param name="pixel">The original pixel's storage.</param>
    /// <param name="data">The inline pixel data.</param>
    /// <param name="opacity">The replacement opacity, if any.</param>
    private Color(Pixel pixel, Vector128<byte> data, float? opacity = null)
    {
        this.pixel = pixel;
        this.data = data;
        this.opacity = opacity;
    }

    /// <summary>
    /// Gets the storage for this value. A default color represents transparent black.
    /// </summary>
    private Pixel Value => this.pixel ?? Pixel<RgbaVector>.Inline;

    /// <summary>
    /// Gets a value indicating whether the original pixel supplies an integer opacity.
    /// </summary>
    private bool HasStoredAlpha => !this.opacity.HasValue && this.Value.HasIntegerAlpha;

    /// <summary>
    /// Gets the alpha representation used by this color's normalized vector.
    /// </summary>
    public PixelAlphaRepresentation AlphaRepresentation
        => this.Value.AlphaRepresentation;

    /// <summary>
    /// Checks whether two <see cref="Color"/> structures are equal.
    /// </summary>
    /// <param name="left">The left hand <see cref="Color"/> operand.</param>
    /// <param name="right">The right hand <see cref="Color"/> operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter;
    /// otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(Color left, Color right) => left.Equals(right);

    /// <summary>
    /// Checks whether two <see cref="Color"/> structures are not equal.
    /// </summary>
    /// <param name="left">The left hand <see cref="Color"/> operand.</param>
    /// <param name="right">The right hand <see cref="Color"/> operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter;
    /// otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(Color left, Color right) => !left.Equals(right);

    /// <summary>
    /// Stores the original pixel without converting its components.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <param name="source">The source pixel.</param>
    /// <returns>The color with the source alpha representation. A pixel without alpha gives an opaque color with straight RGB.</returns>
    public static Color FromPixel<TPixel>(TPixel source)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (Unsafe.SizeOf<TPixel>() > Vector128<byte>.Count)
        {
            return new Color(new Pixel<TPixel>(source), default);
        }

        // The shared reader identifies the pixel format. Each color keeps its own bytes.
        // Start with zeros so two identical pixels also have identical unused bytes.
        Vector128<byte> data = default;
        Unsafe.WriteUnaligned(ref Unsafe.As<Vector128<byte>, byte>(ref data), source);
        return new Color(Pixel<TPixel>.Inline, data);
    }

    /// <summary>
    /// Creates a <see cref="Color"/> from a normalized <see cref="Vector4"/>.
    /// </summary>
    /// <param name="source">The unassociated vector to load the color from.</param>
    /// <returns>The <see cref="Color"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Color FromNormalizedVector(Vector4 source)
        => FromNormalizedVector(source, PixelAlphaRepresentation.Unassociated);

    /// <summary>
    /// Creates a <see cref="Color"/> from a normalized <see cref="Vector4"/> with the specified alpha representation.
    /// </summary>
    /// <param name="source">The vector to load the color from.</param>
    /// <param name="alphaRepresentation">The alpha representation of <paramref name="source"/>.</param>
    /// <returns>The <see cref="Color"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Color FromNormalizedVector(Vector4 source, PixelAlphaRepresentation alphaRepresentation)
        => alphaRepresentation == PixelAlphaRepresentation.Associated
            ? FromPixel(PixelOperations<RgbaVectorP>.Instance.FromVector4WithoutCompanding(
                Configuration.Default,
                source,
                PixelVectorRepresentation.AssociatedNormalized))
            : FromPixel(PixelOperations<RgbaVector>.Instance.FromVector4WithoutCompanding(
                Configuration.Default,
                source,
                PixelVectorRepresentation.UnassociatedNormalized));

    /// <summary>
    /// Creates colors from normalized vectors with straight RGB.
    /// </summary>
    /// <param name="source">The source vector span.</param>
    /// <param name="destination">The output span. Supply at least one color per vector.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void FromNormalizedVector(ReadOnlySpan<Vector4> source, Span<Color> destination)
        => FromNormalizedVector(source, destination, PixelAlphaRepresentation.Unassociated);

    /// <summary>
    /// Creates colors from normalized vectors with the specified alpha representation.
    /// </summary>
    /// <param name="source">The source vector span.</param>
    /// <param name="destination">The output span. Supply at least one color per vector.</param>
    /// <param name="alphaRepresentation">The alpha representation of the source vectors.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void FromNormalizedVector(ReadOnlySpan<Vector4> source, Span<Color> destination, PixelAlphaRepresentation alphaRepresentation)
    {
        Guard.DestinationShouldNotBeTooShort(source, destination, nameof(destination));

        for (int i = 0; i < source.Length; i++)
        {
            destination[i] = FromNormalizedVector(source[i], alphaRepresentation);
        }
    }

    /// <summary>
    /// Stores each original pixel without converting its components.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <param name="source">The source pixels.</param>
    /// <param name="destination">The output span. Supply at least one color per pixel.</param>
    public static void FromPixel<TPixel>(ReadOnlySpan<TPixel> source, Span<Color> destination)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Guard.DestinationShouldNotBeTooShort(source, destination, nameof(destination));

        for (int i = 0; i < source.Length; i++)
        {
            destination[i] = FromPixel(source[i]);
        }
    }

    /// <summary>
    /// Reads a hexadecimal color. Each component uses one or two digits. If the text omits alpha, the color is opaque.
    /// </summary>
    /// <param name="hex">Three, four, six or eight hexadecimal digits with an optional leading number sign.</param>
    /// <param name="format">The position of alpha in hexadecimal text. The default is <see cref="ColorHexFormat.Rgba"/>.</param>
    /// <returns>
    /// The <see cref="Color"/> equivalent of the hexadecimal input.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="hex"/> is null.</exception>
    /// <exception cref="ArgumentException">The text does not represent a hexadecimal color in the requested format.</exception>
    public static Color ParseHex(string hex, ColorHexFormat format = ColorHexFormat.Rgba)
    {
        Guard.NotNull(hex, nameof(hex));

        if (!TryParseHex(hex, out Color color, format))
        {
            throw new ArgumentException("Hexadecimal string is not in the correct format.", nameof(hex));
        }

        return color;
    }

    /// <summary>
    /// Reads a hexadecimal color. Each component uses one or two digits. If the text omits alpha, the color is opaque.
    /// </summary>
    /// <param name="hex">Three, four, six or eight hexadecimal digits with an optional leading number sign.</param>
    /// <param name="result">The color, or the default color on failure.</param>
    /// <param name="format">The position of alpha in hexadecimal text. The default is <see cref="ColorHexFormat.Rgba"/>.</param>
    /// <returns>True if the text represents a color.</returns>
    public static bool TryParseHex(string hex, out Color result, ColorHexFormat format = ColorHexFormat.Rgba)
    {
        result = default;

        if (format == ColorHexFormat.Argb)
        {
            if (TryParseArgbHex(hex, out Argb32 argb))
            {
                result = FromPixel(argb);
                return true;
            }
        }
        else if (format == ColorHexFormat.Rgba)
        {
            if (TryParseRgbaHex(hex, out Rgba32 rgba))
            {
                result = FromPixel(rgba);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Gets a <see cref="Color"/> from the given input string.
    /// </summary>
    /// <param name="input">
    /// The name of the color or the hexadecimal representation of the combined color components.
    /// </param>
    /// <param name="format">The position of alpha in hexadecimal text. The default is <see cref="ColorHexFormat.Rgba"/>.</param>
    /// <returns>
    /// The <see cref="Color"/> equivalent of the input string.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> is null.</exception>
    /// <exception cref="ArgumentException">The text does not represent a named or hexadecimal color.</exception>
    public static Color Parse(string input, ColorHexFormat format = ColorHexFormat.Rgba)
    {
        Guard.NotNull(input, nameof(input));

        if (!TryParse(input, out Color color, format))
        {
            throw new ArgumentException("Input string is not in the correct format.", nameof(input));
        }

        return color;
    }

    /// <summary>
    /// Tries to create a new instance of the <see cref="Color"/> struct from the given input string.
    /// </summary>
    /// <param name="input">
    /// The name of the color or the hexadecimal representation of the combined color components.
    /// </param>
    /// <param name="result">The color, or the default color on failure.</param>
    /// <param name="format">The position of alpha in hexadecimal text. The default is <see cref="ColorHexFormat.Rgba"/>.</param>
    /// <returns>True if the text represents a color.</returns>
    public static bool TryParse(string input, out Color result, ColorHexFormat format = ColorHexFormat.Rgba)
    {
        result = default;

        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        if (NamedColorsLookupLazy.Value.TryGetValue(input, out result))
        {
            return true;
        }

        result = default;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        return TryParseHex(input, out result, format);
    }

    /// <summary>
    /// Returns a copy of the color with a new opacity.
    /// </summary>
    /// <param name="alpha">The new opacity. The method limits the value to the range from 0 to 1.</param>
    /// <returns>The color with the new opacity.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Color WithAlpha(float alpha)
    {
        // Store the replacement separately. Repeated edits then use the original RGB values
        // without rounding them to the source precision after each change.
        alpha = ColorNumerics.ClampToFinite(alpha, 0, 1);
        return new Color(this.Value, this.data, alpha);
    }

    /// <summary>
    /// Returns eight hexadecimal digits without a leading number sign.
    /// Each component uses eight bits. This format cannot preserve higher precision or extended RGB values.
    /// </summary>
    /// <param name="format">
    /// The format of the hexadecimal string to return. Defaults to <see cref="ColorHexFormat.Rgba"/>.
    /// </param>
    /// <returns>A hexadecimal string representation of the value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the <paramref name="format"/> is not supported.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public string ToHex(ColorHexFormat format = ColorHexFormat.Rgba)
    {
        Rgba32 rgba = this.ToPixel<Rgba32>();

        // Hexadecimal text starts with the most significant digit. Put the first component
        // in the high byte, independent of its position in the pixel.
        uint hexOrder = format switch
        {
            ColorHexFormat.Argb => (uint)((rgba.B << 0) | (rgba.G << 8) | (rgba.R << 16) | (rgba.A << 24)),
            ColorHexFormat.Rgba => (uint)((rgba.A << 0) | (rgba.B << 8) | (rgba.G << 16) | (rgba.R << 24)),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported color hex format.")
        };

        return hexOrder.ToString("X8", CultureInfo.InvariantCulture);
    }

    /// <inheritdoc />
    public override string ToString() => this.ToHex(ColorHexFormat.Rgba);

    /// <summary>
    /// Converts the color to a pixel.
    /// The conversion preserves the RGB encoding regardless of <see cref="Configuration.Compand"/>.
    /// </summary>
    /// <typeparam name="TPixel">The destination pixel format.</typeparam>
    /// <param name="configuration">The conversion configuration. The default is <see cref="Configuration.Default"/>.</param>
    /// <returns>The packed pixel.</returns>
    public TPixel ToPixel<TPixel>(Configuration? configuration = null)
        where TPixel : unmanaged, IPixel<TPixel>
        => this.Value.ToPixel<TPixel>(configuration ?? Configuration.Default, this.data, this.opacity);

    /// <summary>
    /// Returns a normalized <see cref="Vector4"/> with the stored <see cref="AlphaRepresentation"/>.
    /// Extended RGB values can be outside the range from 0 to 1.
    /// The vector contains red, green, blue and alpha in that order.
    /// </summary>
    /// <returns>The <see cref="Vector4"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector4 ToNormalizedVector4() => this.ToNormalizedVector4(this.AlphaRepresentation);

    /// <summary>
    /// Expands the color into a normalized <see cref="Vector4"/> using the specified alpha representation.
    /// Extended RGB values can be outside the range from 0 to 1.
    /// </summary>
    /// <param name="alphaRepresentation">
    /// The alpha representation to apply. <see cref="PixelAlphaRepresentation.Associated"/> returns color components
    /// multiplied by alpha. Other representations return color components independent of alpha.
    /// </param>
    /// <param name="configuration">
    /// The configuration for the source pixel. The default is <see cref="Configuration.Default"/>.
    /// The conversion preserves the RGB encoding regardless of <see cref="Configuration.Compand"/>.
    /// </param>
    /// <returns>The <see cref="Vector4"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector4 ToNormalizedVector4(PixelAlphaRepresentation alphaRepresentation, Configuration? configuration = null)
    {
        configuration ??= Configuration.Default;
        bool associated = alphaRepresentation == PixelAlphaRepresentation.Associated;
        if (this.opacity.HasValue)
        {
            // Recover straight RGB with the original alpha before replacing it.
            // If the caller requests associated RGB, multiply by the new alpha only once.
            Vector4 vector = this.Value.ToVector4(configuration, this.data, PixelVectorRepresentation.UnassociatedNormalized);
            vector.W = this.opacity.Value;
            return PixelOperations.ReadFloatingPoint(vector, false, associated, false);
        }

        return this.Value.ToVector4(
            configuration,
            this.data,
            associated ? PixelVectorRepresentation.AssociatedNormalized : PixelVectorRepresentation.UnassociatedNormalized);
    }

    /// <summary>
    /// Packs stored colors with the caller's configuration.
    /// The conversion preserves the RGB encoding regardless of <see cref="Configuration.Compand"/>.
    /// </summary>
    /// <typeparam name="TPixel">The destination pixel format.</typeparam>
    /// <param name="source">The source colors.</param>
    /// <param name="destination">The output span. Supply at least one pixel per color.</param>
    /// <param name="configuration">The conversion configuration. The default is <see cref="Configuration.Default"/>.</param>
    public static void ToPixel<TPixel>(ReadOnlySpan<Color> source, Span<TPixel> destination, Configuration? configuration = null)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        configuration ??= Configuration.Default;

        Guard.DestinationShouldNotBeTooShort(source, destination, nameof(destination));

        // Adjacent colors can have different pixel formats. Group only inline pixels with
        // the same reader. A replacement opacity needs the single-pixel conversion because
        // the bulk conversion reads the original alpha from each pixel.
        while (!source.IsEmpty)
        {
            Pixel reader = source[0].Value;
            int count = 1;
            if (reader.IsInline && !source[0].opacity.HasValue)
            {
                while (count < source.Length && ReferenceEquals(reader, source[count].Value) && !source[count].opacity.HasValue)
                {
                    count++;
                }
            }

            if (count == 1)
            {
                destination[0] = source[0].ToPixel<TPixel>(configuration);
            }
            else
            {
                reader.ToPixel(configuration, source[..count], destination[..count]);
            }

            source = source[count..];
            destination = destination[count..];
        }
    }

    /// <summary>
    /// Compares two colors, including their alpha representations and any replacement opacity.
    /// </summary>
    /// <param name="other">The color to compare.</param>
    /// <returns>Whether both colors are equal.</returns>
    public bool Equals(Color other)
    {
        if (this.AlphaRepresentation != other.AlphaRepresentation)
        {
            return false;
        }

        if (ReferenceEquals(this.pixel, other.pixel) && this.data == other.data && this.opacity == other.opacity)
        {
            return true;
        }

        if (this.Value.RequiresOriginalPrecision || other.Value.RequiresOriginalPrecision)
        {
            // The number of bits in a component determines whether a common representation can preserve it.
            return this.Value.Equals(this, other);
        }

        Vector4 vector = this.ToNormalizedVector4();
        if (!vector.Equals(other.ToNormalizedVector4()))
        {
            return false;
        }

        if (this.AlphaRepresentation == PixelAlphaRepresentation.Associated)
        {
            // At zero opacity the associated vector can hide straight RGB after an edit.
            return vector.W != 0F || this.ToNormalizedVector4(PixelAlphaRepresentation.Unassociated)
                .Equals(other.ToNormalizedVector4(PixelAlphaRepresentation.Unassociated));
        }

        // Between zero and one, a stored alpha code and a floating-point opacity can
        // have the same normalized value but round differently. Compare the alpha source
        // as well as the component codes. Both representations store zero and one exactly.
        return (vector.W is 0F or 1F || this.HasStoredAlpha == other.HasStoredAlpha) &&
            this.ToPixel<Rgba128>() == other.ToPixel<Rgba128>();
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Color other && this.Equals(other);

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override int GetHashCode()
        => HashCode.Combine(this.ToNormalizedVector4(), this.AlphaRepresentation);

    /// <summary>
    /// Reads RGB, RGBA, RRGGBB or RRGGBBAA text into a <see cref="Rgba32"/> pixel.
    /// </summary>
    /// <param name="hex">The hexadecimal digits with an optional leading number sign.</param>
    /// <param name="result">The pixel value, or the default pixel on failure.</param>
    /// <returns>True if the text represents a color.</returns>
    private static bool TryParseRgbaHex(string? hex, out Rgba32 result)
    {
        result = default;

        if (!TryConvertToRgbaUInt32(hex, out uint packedValue))
        {
            return false;
        }

        result = Unsafe.As<uint, Rgba32>(ref packedValue);
        return true;
    }

    /// <summary>
    /// Reads RGB, ARGB, RRGGBB or AARRGGBB text into a <see cref="Argb32"/> pixel.
    /// </summary>
    /// <param name="hex">The hexadecimal digits with an optional leading number sign.</param>
    /// <param name="result">The pixel value, or the default pixel on failure.</param>
    /// <returns>True if the text represents a color.</returns>
    private static bool TryParseArgbHex(string? hex, out Argb32 result)
    {
        result = default;

        if (!TryConvertToArgbUInt32(hex, out uint packedValue))
        {
            return false;
        }

        result = Unsafe.As<uint, Argb32>(ref packedValue);
        return true;
    }

    /// <summary>
    /// Reads a hexadecimal color in RGBA order. If the text omits alpha, the color is opaque.
    /// </summary>
    /// <param name="value">Three, four, six or eight hexadecimal digits with an optional leading number sign.</param>
    /// <param name="result">The packed pixel. The low byte contains red.</param>
    /// <returns>True if the length and all digits are valid.</returns>
    private static bool TryConvertToRgbaUInt32(string? value, out uint result)
    {
        result = default;

        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        ReadOnlySpan<char> hex = value.AsSpan();

        if (hex[0] == '#')
        {
            hex = hex[1..];
        }

        byte a = 255, r, g, b;

        switch (hex.Length)
        {
            case 8:
                if (!TryParseByte(hex[0], hex[1], out r) ||
                    !TryParseByte(hex[2], hex[3], out g) ||
                    !TryParseByte(hex[4], hex[5], out b) ||
                    !TryParseByte(hex[6], hex[7], out a))
                {
                    return false;
                }

                break;

            case 6:
                if (!TryParseByte(hex[0], hex[1], out r) ||
                    !TryParseByte(hex[2], hex[3], out g) ||
                    !TryParseByte(hex[4], hex[5], out b))
                {
                    return false;
                }

                break;

            case 4:
                if (!TryExpand(hex[0], out r) ||
                    !TryExpand(hex[1], out g) ||
                    !TryExpand(hex[2], out b) ||
                    !TryExpand(hex[3], out a))
                {
                    return false;
                }

                break;

            case 3:
                if (!TryExpand(hex[0], out r) ||
                    !TryExpand(hex[1], out g) ||
                    !TryExpand(hex[2], out b))
                {
                    return false;
                }

                break;

            default:
                return false;
        }

        result = (uint)(r | (g << 8) | (b << 16) | (a << 24)); // RGBA layout
        return true;
    }

    /// <summary>
    /// Reads a hexadecimal color in ARGB order. If the text omits alpha, the color is opaque.
    /// </summary>
    /// <param name="value">Three, four, six or eight hexadecimal digits with an optional leading number sign.</param>
    /// <param name="result">The packed pixel. The low byte contains alpha.</param>
    /// <returns>True if the length and all digits are valid.</returns>
    private static bool TryConvertToArgbUInt32(string? value, out uint result)
    {
        result = default;

        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        ReadOnlySpan<char> hex = value.AsSpan();

        if (hex[0] == '#')
        {
            hex = hex[1..];
        }

        byte a = 255, r, g, b;

        switch (hex.Length)
        {
            case 8:
                if (!TryParseByte(hex[0], hex[1], out a) ||
                    !TryParseByte(hex[2], hex[3], out r) ||
                    !TryParseByte(hex[4], hex[5], out g) ||
                    !TryParseByte(hex[6], hex[7], out b))
                {
                    return false;
                }

                break;

            case 6:
                if (!TryParseByte(hex[0], hex[1], out r) ||
                    !TryParseByte(hex[2], hex[3], out g) ||
                    !TryParseByte(hex[4], hex[5], out b))
                {
                    return false;
                }

                break;

            case 4:
                if (!TryExpand(hex[0], out a) ||
                    !TryExpand(hex[1], out r) ||
                    !TryExpand(hex[2], out g) ||
                    !TryExpand(hex[3], out b))
                {
                    return false;
                }

                break;

            case 3:
                if (!TryExpand(hex[0], out r) ||
                    !TryExpand(hex[1], out g) ||
                    !TryExpand(hex[2], out b))
                {
                    return false;
                }

                break;

            default:
                return false;
        }

        result = (uint)((b << 24) | (g << 16) | (r << 8) | a);
        return true;
    }

    /// <summary>
    /// Combines two hexadecimal digits into one byte.
    /// </summary>
    /// <param name="hi">The high digit.</param>
    /// <param name="lo">The low digit.</param>
    /// <param name="value">The byte value, or zero on failure.</param>
    /// <returns>True if both digits are valid.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryParseByte(char hi, char lo, out byte value)
    {
        if (TryConvertHexCharToByte(hi, out byte high) && TryConvertHexCharToByte(lo, out byte low))
        {
            value = (byte)((high << 4) | low);
            return true;
        }

        value = 0;
        return false;
    }

    /// <summary>
    /// Repeats one hexadecimal digit to expand a short color component to eight bits.
    /// </summary>
    /// <param name="c">The hexadecimal digit.</param>
    /// <param name="value">The expanded byte, or zero on failure.</param>
    /// <returns>True if the digit is valid.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryExpand(char c, out byte value)
    {
        if (TryConvertHexCharToByte(c, out byte nibble))
        {
            // Repeating the digit maps 0 to 0x00 and F to 0xFF.
            value = (byte)((nibble << 4) | nibble);
            return true;
        }

        value = 0;
        return false;
    }

    /// <summary>
    /// Reads one hexadecimal digit in either case.
    /// </summary>
    /// <param name="c">The character to read.</param>
    /// <param name="value">The value from 0 to 15, or zero on failure.</param>
    /// <returns>True if the character is a hexadecimal digit.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryConvertHexCharToByte(char c, out byte value)
    {
        if ((uint)(c - '0') <= 9)
        {
            value = (byte)(c - '0');
            return true;
        }

        char lower = (char)(c | 0x20); // Normalize to lowercase

        if ((uint)(lower - 'a') <= 5)
        {
            value = (byte)(lower - 'a' + 10);
            return true;
        }

        value = 0;
        return false;
    }

    /// <summary>
    /// Keeps the source type available after the caller stores a pixel in a non-generic color.
    /// </summary>
    private abstract class Pixel
    {
        /// <summary>
        /// Gets the alpha representation of the stored components.
        /// </summary>
        public abstract PixelAlphaRepresentation AlphaRepresentation { get; }

        /// <summary>
        /// Gets a value indicating whether the original pixel fits in the color.
        /// </summary>
        public abstract bool IsInline { get; }

        /// <summary>
        /// Gets a value indicating whether equality requires the original component precision.
        /// </summary>
        public abstract bool RequiresOriginalPrecision { get; }

        /// <summary>
        /// Gets a value indicating whether the source has an unsigned alpha code.
        /// </summary>
        public abstract bool HasIntegerAlpha { get; }

        /// <summary>
        /// Converts the stored value using its original pixel operations.
        /// </summary>
        public abstract TDestination ToPixel<TDestination>(Configuration configuration, Vector128<byte> data, float? opacity)
            where TDestination : unmanaged, IPixel<TDestination>;

        /// <summary>
        /// Passes a run of original samples to the bulk conversion for the source format.
        /// </summary>
        public abstract void ToPixel<TDestination>(Configuration configuration, ReadOnlySpan<Color> source, Span<TDestination> destination)
            where TDestination : unmanaged, IPixel<TDestination>;

        /// <summary>
        /// Reads the normalized components with the requested alpha representation.
        /// </summary>
        public abstract Vector4 ToVector4(Configuration configuration, Vector128<byte> data, PixelVectorRepresentation representation);

        /// <summary>
        /// Compares the original pixels without reducing their precision.
        /// </summary>
        public abstract bool Equals(in Color left, in Color right);
    }

    /// <summary>
    /// Reads an original pixel from the inline bytes or from a larger stored value.
    /// </summary>
    /// <typeparam name="TPixel">The original format.</typeparam>
    private sealed class Pixel<TPixel> : Pixel
        where TPixel : unmanaged, IPixel<TPixel>
    {
        /// <summary>
        /// The shared reader for all inline values of this format.
        /// </summary>
        public static readonly Pixel<TPixel> Inline = new(default);

        /// <summary>
        /// Indicates whether equality requires a comparison in the original pixel format.
        /// </summary>
        // A float has 24 bits of precision. If the precision is unknown or exceeds 24 bits,
        // normalized values can hide differences. Floating-point and unsigned operations
        // already supply the values for the vector and integer comparisons.
        private static readonly bool CompareOriginal =
            PixelOperations<TPixel>.PixelInfo.ComponentInfo?.GetMaximumComponentPrecision() is null or > 24 &&
            PixelOperations<TPixel>.Instance.Unsigned is null &&
            PixelOperations<TPixel>.Instance.Encoding != ComponentEncoding.FloatingPoint;

        private readonly TPixel value;

        /// <summary>
        /// Initializes a new instance of the <see cref="Pixel{TPixel}"/> class.
        /// </summary>
        /// <param name="value">The pixel if it exceeds the inline capacity.</param>
        public Pixel(TPixel value) => this.value = value;

        /// <inheritdoc />
        public override bool IsInline => Unsafe.SizeOf<TPixel>() <= Vector128<byte>.Count;

        /// <inheritdoc />
        public override bool RequiresOriginalPrecision => CompareOriginal;

        /// <inheritdoc />
        public override bool HasIntegerAlpha
            => PixelOperations<TPixel>.PixelInfo.AlphaRepresentation != PixelAlphaRepresentation.None &&
            PixelOperations<TPixel>.Instance.Unsigned is not null;

        /// <inheritdoc />
        public override PixelAlphaRepresentation AlphaRepresentation
            => PixelOperations<TPixel>.PixelInfo.AlphaRepresentation == PixelAlphaRepresentation.Associated
                ? PixelAlphaRepresentation.Associated
                : PixelAlphaRepresentation.Unassociated;

        /// <inheritdoc />
        public override TDestination ToPixel<TDestination>(Configuration configuration, Vector128<byte> data, float? opacity)
            => opacity is float alpha
                ? PixelOperations.ConvertWithAlpha<TPixel, TDestination>(configuration, this.Read(data), alpha)
                : PixelOperations<TPixel>.Instance.To<TDestination>(configuration, this.Read(data));

        /// <inheritdoc />
        public override void ToPixel<TDestination>(Configuration configuration, ReadOnlySpan<Color> source, Span<TDestination> destination)
        {
            // The destination already has the required layout for a same-format copy.
            if (ReferenceEquals(PixelOperations<TPixel>.Instance, PixelOperations<TDestination>.Instance))
            {
                Span<TPixel> output = MemoryMarshal.Cast<TDestination, TPixel>(destination);
                for (int i = 0; i < source.Length; i++)
                {
                    output[i] = this.Read(source[i].data);
                }

                return;
            }

            // A color includes its reader. Gather only the pixel data into contiguous storage.
            // Only inline formats reach this method. The block holds at most 64 × 16 bytes.
            InlineArray64<TPixel> buffer = default;
            Span<TPixel> pixels = buffer;
            PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
            while (!source.IsEmpty)
            {
                int count = Math.Min(source.Length, pixels.Length);
                for (int i = 0; i < count; i++)
                {
                    pixels[i] = this.Read(source[i].data);
                }

                operations.To(configuration, pixels[..count], destination[..count]);
                source = source[count..];
                destination = destination[count..];
            }
        }

        /// <inheritdoc />
        public override Vector4 ToVector4(Configuration configuration, Vector128<byte> data, PixelVectorRepresentation representation)
            => PixelOperations<TPixel>.Instance.ToVector4WithoutCompanding(configuration, this.Read(data), representation);

        /// <inheritdoc />
        public override bool Equals(in Color left, in Color right)
        {
            if (right.Value is not Pixel<TPixel> other)
            {
                return false;
            }

            if (!left.opacity.HasValue && !right.opacity.HasValue)
            {
                return this.Read(left.data).Equals(other.Read(right.data));
            }

            // A replacement opacity can mask a difference in straight RGB. Conversely,
            // two distinct component codes can round to the same float. Compare both forms.
            return left.ToNormalizedVector4(PixelAlphaRepresentation.Unassociated).Equals(right.ToNormalizedVector4(PixelAlphaRepresentation.Unassociated)) &&
                left.ToPixel<TPixel>().Equals(right.ToPixel<TPixel>());
        }

        /// <summary>
        /// Reads the same bytes that <see cref="FromPixel{TPixel}(TPixel)"/> stored.
        /// </summary>
        private TPixel Read(Vector128<byte> data)
            => Unsafe.SizeOf<TPixel>() <= Vector128<byte>.Count
                ? Unsafe.ReadUnaligned<TPixel>(ref Unsafe.As<Vector128<byte>, byte>(ref data))
                : this.value;
    }
}
