// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.ColorProfiles.Icc;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Webp.ColorConverters;

/// <summary>
/// Converts rows between RGB and the native samples of one WebP color type.
/// </summary>
internal abstract partial class WebpColorConverterBase
{
    /// <summary>
    /// The shared converter for lossy YCbCr samples.
    /// </summary>
    private static readonly WebpColorConverterBase YCbCrConverter = new WebpColorConverter<YCbCrOperator>();

    /// <summary>
    /// The shared converter for lossless RGB and RGBA samples.
    /// </summary>
    private static readonly WebpColorConverterBase RgbConverter = new WebpColorConverter<RgbOperator>();

    /// <summary>
    /// Gets the converter for a WebP color type.
    /// </summary>
    /// <param name="colorType">The color type of the native samples.</param>
    /// <returns>The matching converter.</returns>
    public static WebpColorConverterBase GetConverter(WebpColorType colorType)
        => colorType switch
        {
            WebpColorType.Yuv => YCbCrConverter,
            WebpColorType.Rgb or WebpColorType.Rgba => RgbConverter,
            _ => throw new InvalidImageContentException($"Unsupported WebP color type {colorType}.")
        };

    /// <summary>
    /// Creates the conversion from an embedded profile to sRGB when required.
    /// </summary>
    /// <param name="configuration">The decoding configuration.</param>
    /// <param name="profile">The embedded profile, if present.</param>
    /// <returns>The configured converter, or null when decoding can proceed without ICC.</returns>
    public static ColorProfileConverter? CreateIccConverter(Configuration configuration, IccProfile? profile)
    {
        if (!IccProfile.TryGetIccProfileForColorConversion(profile, out IccProfile? sourceProfile))
        {
            return null;
        }

        ColorConversionOptions options = new()
        {
            SourceIccProfile = sourceProfile,
            TargetIccProfile = CompactSrgbV4Profile.Profile,
            MemoryAllocator = configuration.MemoryAllocator
        };

        return ColorProfileConverter.CreateIccForDecoding(options);
    }

    /// <summary>
    /// Converts two rows of BGRA pixels to two luma rows and one half-resolution chroma row.
    /// </summary>
    /// <remarks>
    /// Each chroma sample is the linear-light average of a 2x2 group of pixels. An odd width ends with a group of one column.
    /// </remarks>
    /// <param name="row0">The first source row.</param>
    /// <param name="row1">The second source row. For the last row of an odd height, it is the first row again.</param>
    /// <param name="weightByAlpha">Whether the chroma average weights each pixel by its alpha.</param>
    /// <param name="y0">The luma of the first row.</param>
    /// <param name="y1">The luma of the second row, or empty when the second row has no output.</param>
    /// <param name="u">The U samples, one for each 2x2 group.</param>
    /// <param name="v">The V samples, one for each 2x2 group.</param>
    public abstract void ConvertFromRgb(
        ReadOnlySpan<Bgra32> row0,
        ReadOnlySpan<Bgra32> row1,
        bool weightByAlpha,
        Span<byte> y0,
        Span<byte> y1,
        Span<byte> u,
        Span<byte> v);

    /// <summary>
    /// Converts one output row to red, green and blue planes. The second and third components are at half resolution:
    /// the conversion interpolates them from the two nearest component rows in the same loop.
    /// </summary>
    /// <param name="c0">The first native component of each pixel of the output row.</param>
    /// <param name="nearC1">The half-resolution second component row nearer to the output row.</param>
    /// <param name="nearC2">The half-resolution third component row nearer to the output row.</param>
    /// <param name="farC1">The other half-resolution second component row.</param>
    /// <param name="farC2">The other half-resolution third component row.</param>
    /// <param name="red">The red codes.</param>
    /// <param name="green">The green codes.</param>
    /// <param name="blue">The blue codes.</param>
    public abstract void ConvertToRgb(
        ReadOnlySpan<byte> c0,
        ReadOnlySpan<byte> nearC1,
        ReadOnlySpan<byte> nearC2,
        ReadOnlySpan<byte> farC1,
        ReadOnlySpan<byte> farC2,
        Span<byte> red,
        Span<byte> green,
        Span<byte> blue);

    /// <summary>
    /// Converts full-resolution native rows through the source profile to straight RGBA vectors.
    /// </summary>
    /// <param name="c0">The first native component of each pixel.</param>
    /// <param name="c1">The second native component of each pixel.</param>
    /// <param name="c2">The third native component of each pixel.</param>
    /// <param name="alpha">The alpha codes, or empty for opaque pixels.</param>
    /// <param name="converter">The configured ICC converter.</param>
    /// <param name="destination">The straight RGBA vectors, one for each pixel.</param>
    public abstract void ConvertToRgb(
        ReadOnlySpan<byte> c0,
        ReadOnlySpan<byte> c1,
        ReadOnlySpan<byte> c2,
        ReadOnlySpan<byte> alpha,
        ColorProfileConverter converter,
        Span<Vector4> destination);

    /// <summary>
    /// Converts decoded BGRA pixels through the source profile to straight RGBA vectors.
    /// </summary>
    /// <param name="source">The decoded BGRA pixels. Each pixel holds the native components and alpha.</param>
    /// <param name="converter">The configured ICC converter.</param>
    /// <param name="destination">The straight RGBA vectors, one for each pixel.</param>
    public abstract void ConvertToRgb(ReadOnlySpan<Bgra32> source, ColorProfileConverter converter, Span<Vector4> destination);

    /// <summary>
    /// Converts straight source vectors through the encoded profile to the BGRA pixels that the encoders read.
    /// </summary>
    /// <param name="configuration">The configuration that the pixel packer uses.</param>
    /// <param name="source">The straight RGBA vectors. The conversion changes them in place.</param>
    /// <param name="converter">The return transform from sRGB to the encoded RGB profile.</param>
    /// <param name="destination">The BGRA pixels, one for each vector.</param>
    public static void ConvertFromRgb(Configuration configuration, Span<Vector4> source, ColorProfileConverter converter, Span<Bgra32> destination)
    {
        // The encoder selects only RGB profiles, so the transform gives the R, G and B components that the encoders read.
        // W stays alpha. Thus, no model transform is necessary, and the pixel packer scales and rounds each component to a byte.
        converter.Convert(source);
        PixelOperations<Bgra32>.Instance.FromUnassociatedScaledVector4Destructive(configuration, source, destination);
    }

    /// <summary>
    /// Converts one row of source pixels to the BGRA pixels that the lossless and lossy encoders read.
    /// </summary>
    /// <remarks>
    /// Without a profile transform and without the clear, the pixels convert directly to BGRA. Otherwise, they go through straight RGBA vectors.
    /// As in the BMP, JPEG and JXL encoders, the clear tests the alpha of the source pixels, before the profile transform and before the
    /// conversion to 8 bits. Thus a source alpha that is not zero keeps its RGB values, also when it rounds to zero in Bgra32.
    /// </remarks>
    /// <typeparam name="TPixel">The type of the source pixels.</typeparam>
    /// <param name="configuration">The configuration that the pixel operations use.</param>
    /// <param name="source">The source pixels.</param>
    /// <param name="converter">The return transform from sRGB to the encoded RGB profile, or null.</param>
    /// <param name="clearTransparentPixels">Whether pixels with zero alpha get all components set to zero.</param>
    /// <param name="vectors">
    /// Straight RGBA scratch with one vector for each source pixel. It can be empty when there is no transform and no clear.
    /// </param>
    /// <param name="destination">The BGRA pixels, one for each source pixel.</param>
    public static void ConvertSourceToBgra<TPixel>(
        Configuration configuration,
        ReadOnlySpan<TPixel> source,
        ColorProfileConverter? converter,
        bool clearTransparentPixels,
        Span<Vector4> vectors,
        Span<Bgra32> destination)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (converter is null && !clearTransparentPixels)
        {
            PixelOperations<TPixel>.Instance.ToBgra32(configuration, source, destination);
            return;
        }

        Span<Vector4> row = vectors[..source.Length];
        PixelOperations<TPixel>.Instance.ToUnassociatedScaledVector4(configuration, source, row);
        if (clearTransparentPixels)
        {
            EncodingUtilities.ReplaceTransparentPixels(row);
        }

        if (converter is null)
        {
            PixelOperations<Bgra32>.Instance.FromUnassociatedScaledVector4Destructive(configuration, row, destination);
        }
        else
        {
            ConvertFromRgb(configuration, row, converter, destination);
        }
    }
}
