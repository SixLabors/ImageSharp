// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.ColorProfiles.Companding;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.ColorProfiles;

/// <summary>
/// Converts pixels and colors using the transfer curves of the selected profiles or RGB working spaces.
/// </summary>
/// <remarks>
/// Pixel operations must leave RGB encoded because the converter applies the transfer curves.
/// The caller supplies the configuration for pixel operations. The converter supplies the allocator for temporary rows.
/// </remarks>
internal static class ColorProfileConverterExtensionsPixelCompatible
{
    /// <summary>
    /// Converts the image in place from the source ICC profile to the target ICC profile.
    /// </summary>
    /// <remarks>
    /// Both profiles must support RGB. The caller must select compatible profiles.
    /// The conversion preserves the alpha channel.
    /// </remarks>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="converter">The converter with both ICC profiles.</param>
    /// <param name="source">The image to convert.</param>
    /// <exception cref="InvalidOperationException">The source or target ICC profile is missing.</exception>
    public static void Convert<TPixel>(this ColorProfileConverter converter, Image<TPixel> source)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Report missing profiles before the first worker writes pixels to the image.
        if (converter.Options.SourceIccProfile is null)
        {
            throw new InvalidOperationException("Source ICC profile is missing.");
        }

        if (converter.Options.TargetIccProfile is null)
        {
            throw new InvalidOperationException("Target ICC profile is missing.");
        }

        // The ICC profiles define both transfer curves. Pass straight, encoded RGB to the converter.
        // Each worker converts one row at a time. Pixel operations restore the stored alpha representation on write.
        source.Mutate(o => o.ProcessPixelRowsAsVector4(
            row => converter.Convert(row),
            PixelConversionModifiers.Normalize | PixelConversionModifiers.UnPremultiply | PixelConversionModifiers.SkipCompanding));
    }

    /// <summary>
    /// Converts source pixels from the converter's source profile to its target profile as straight, normalized vectors.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <param name="converter">The color profile converter configured with source and target ICC profiles.</param>
    /// <param name="configuration">The pixel configuration. The profiles or working spaces supply the transfer curves.</param>
    /// <param name="source">The source pixels, which remain unchanged.</param>
    /// <param name="destination">The destination vectors.</param>
    /// <param name="rgb">Caller-owned storage that gets a copy of the converted RGB components.</param>
    public static void Convert<TPixel>(
        this ColorProfileConverter converter, Configuration configuration, ReadOnlySpan<TPixel> source, Span<Vector4> destination, Span<Rgb> rgb)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Both output buffers can contain space for more than one row.
        Span<Vector4> row = destination[..source.Length];
        Span<Rgb> colors = rgb[..source.Length];
        PixelOperations<TPixel>.Instance.ToVector4WithoutCompanding(configuration, source, row, PixelVectorRepresentation.UnassociatedNormalized);
        converter.Convert(row);
        Rgb.FromScaledVector4(row, colors);
    }

    /// <summary>
    /// Converts source pixels between the configured ICC profiles or RGB working spaces as straight, normalized vectors.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <param name="converter">The converter configured with source and target profiles or working spaces.</param>
    /// <param name="configuration">The pixel configuration. The profiles or working spaces supply the transfer curves.</param>
    /// <param name="source">The source pixels, which remain unchanged.</param>
    /// <param name="destination">The destination vectors.</param>
    public static void Convert<TPixel>(
        this ColorProfileConverter converter, Configuration configuration, ReadOnlySpan<TPixel> source, Span<Vector4> destination)
        where TPixel : unmanaged, IPixel<TPixel>
        => converter.Convert(configuration, source, destination, PixelAlphaRepresentation.Unassociated);

    /// <summary>
    /// Converts source pixels between the configured profiles or working spaces with the requested output alpha representation.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <param name="converter">The converter configured with source and target profiles or working spaces.</param>
    /// <param name="configuration">The pixel configuration. The profiles or working spaces supply the transfer curves.</param>
    /// <param name="source">The source pixels, which remain unchanged.</param>
    /// <param name="destination">The converted floating-point components.</param>
    /// <param name="alphaRepresentation">The alpha representation required by the destination components.</param>
    public static void Convert<TPixel>(
        this ColorProfileConverter converter,
        Configuration configuration,
        ReadOnlySpan<TPixel> source,
        Span<Vector4> destination,
        PixelAlphaRepresentation alphaRepresentation)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Pixel cores process matching spans. Restrict a pooled buffer to the active row before conversion.
        destination = destination[..source.Length];
        PixelOperations<TPixel>.Instance.ToVector4WithoutCompanding(configuration, source, destination, PixelVectorRepresentation.UnassociatedNormalized);
        converter.ConvertRgb(destination);

        // The transfer curves require straight RGB. Apply alpha to the converted vectors
        // before the caller uses them. A round trip through the source format can lose precision.
        if (alphaRepresentation == PixelAlphaRepresentation.Associated)
        {
            Apply<ReadOperator<ClampOperator, CompandingUtilities.IdentityCurve, AssociatedAlphaOperator>>(destination, destination);
        }
    }

    /// <summary>
    /// Converts floating-point components between the configured profiles or working spaces and packs the destination pixels.
    /// </summary>
    /// <typeparam name="TPixel">The destination pixel format.</typeparam>
    /// <param name="converter">The converter configured with source and target profiles or working spaces.</param>
    /// <param name="configuration">The pixel configuration. The profiles or working spaces supply the transfer curves.</param>
    /// <param name="source">The encoded components. Conversion modifies these samples in place.</param>
    /// <param name="destination">The destination pixels.</param>
    /// <param name="alphaRepresentation">The alpha representation of the source components.</param>
    public static void Convert<TPixel>(
        this ColorProfileConverter converter,
        Configuration configuration,
        Span<Vector4> source,
        Span<TPixel> destination,
        PixelAlphaRepresentation alphaRepresentation)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        destination = destination[..source.Length];

        // The profile needs straight RGB. The alpha operator also handles zero alpha,
        // so the profile conversion never needs to divide by the opacity.
        if (alphaRepresentation == PixelAlphaRepresentation.Associated)
        {
            Apply<UnassociatedAlphaOperator>(source, source);
        }

        converter.ConvertRgb(source);

        // Keep the converted RGB values at vector precision until the last step.
        // Pixel operations then apply the destination range, alpha representation and rounding.
        PixelOperations<TPixel>.Instance.FromVector4WithoutCompanding(configuration, source, destination, PixelVectorRepresentation.UnassociatedNormalized);
    }

    /// <summary>
    /// Converts RGB in a floating-point pixel row while retaining alpha.
    /// </summary>
    /// <param name="converter">The configured color converter.</param>
    /// <param name="row">The straight components to update in place.</param>
    private static void ConvertRgb(this ColorProfileConverter converter, Span<Vector4> row)
    {
        if (converter.ShouldUseIccProfiles())
        {
            converter.Convert(row);
            return;
        }

        InlineArray64<Rgb> storage = default;
        Span<Rgb> rgb = storage;

        // Each Rgb value has three components. Each source vector also has alpha.
        // Copy RGB into a separate block so writes cannot overwrite unread components.
        // WithXYZ replaces only the color components in the original row.
        while (!row.IsEmpty)
        {
            int count = Math.Min(row.Length, rgb.Length);
            Span<Vector4> block = row[..count];
            Span<Rgb> colors = rgb[..count];
            Rgb.FromScaledVector4(block, colors);
            converter.Convert(colors, colors);
            Numerics.WithXYZ(MemoryMarshal.Cast<Rgb, Vector3>(colors), block);
            row = row[count..];
        }
    }

    /// <summary>
    /// Converts encoded colors in place through the configured ICC profiles and packs them in the destination pixel format.
    /// </summary>
    /// <typeparam name="TPixel">The destination pixel format.</typeparam>
    /// <param name="converter">The converter configured with source and target ICC profiles.</param>
    /// <param name="configuration">The pixel configuration. The profiles or working spaces supply the transfer curves.</param>
    /// <param name="colors">The encoded colors to convert.</param>
    public static void Convert<TPixel>(this ColorProfileConverter converter, Configuration configuration, Span<Color> colors)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using IMemoryOwner<Vector4> vectorBuffer = converter.Options.MemoryAllocator.Allocate<Vector4>(colors.Length);
        Span<Vector4> vectors = vectorBuffer.Memory.Span;

        // The colors can come from different pixel formats. Read each as straight RGB
        // so the converter can use one profile for the entire row.
        for (int i = 0; i < colors.Length; i++)
        {
            vectors[i] = colors[i].ToNormalizedVector4(PixelAlphaRepresentation.Unassociated, configuration);
        }

        converter.Convert(vectors[..colors.Length]);

        // Bound the stack storage independently of the pixel size. All built-in formats fit.
        // If a custom pixel exceeds the whole block, use the allocator for that format.
        InlineArray64<Vector4> storage = default;
        Span<TPixel> buffer = MemoryMarshal.Cast<Vector4, TPixel>(storage[..]);
        using IMemoryOwner<TPixel>? owner = buffer.IsEmpty ? converter.Options.MemoryAllocator.Allocate<TPixel>(1) : null;
        Span<TPixel> pixels = owner is null ? buffer : owner.Memory.Span;

        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
        while (!colors.IsEmpty)
        {
            int count = Math.Min(colors.Length, pixels.Length);
            operations.FromVector4WithoutCompanding(configuration, vectors[..count], pixels[..count], PixelVectorRepresentation.UnassociatedNormalized);
            Color.FromPixel(pixels[..count], colors[..count]);
            vectors = vectors[count..];
            colors = colors[count..];
        }
    }

    /// <summary>
    /// Converts a color through the configured ICC profiles at the destination pixel precision.
    /// A destination without alpha gives an opaque color with straight RGB.
    /// </summary>
    /// <typeparam name="TPixel">The destination pixel format.</typeparam>
    /// <param name="converter">The converter configured with source and target ICC profiles.</param>
    /// <param name="configuration">The pixel configuration. The profiles or working spaces supply the transfer curves.</param>
    /// <param name="color">The encoded color to convert.</param>
    /// <returns>The converted color.</returns>
    public static Color Convert<TPixel>(this ColorProfileConverter converter, Configuration configuration, Color color)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Vector4 source = color.ToNormalizedVector4(PixelAlphaRepresentation.Unassociated, configuration);
        Rgb converted = converter.ConvertUsingIccProfile<Rgb, Rgb>(Rgb.FromScaledVector4(source));

        // ICC transforms straight RGB. The destination pixel format sets the precision of the original alpha.
        Vector4 result = new(converted.ToScaledVector3(), source.W);
        TPixel pixel = PixelOperations<TPixel>.Instance.FromVector4WithoutCompanding(configuration, result, PixelVectorRepresentation.UnassociatedNormalized);
        return Color.FromPixel(pixel);
    }

    /// <summary>
    /// Converts normalized vector RGB components in place while preserving their alpha components.
    /// </summary>
    /// <remarks>
    /// This step preserves extended RGB values. The destination format sets the limits during pixel conversion.
    /// </remarks>
    /// <param name="converter">The color profile converter configured with source and target ICC profiles.</param>
    /// <param name="row">The normalized vectors whose RGB components are converted.</param>
    public static void Convert(this ColorProfileConverter converter, Span<Vector4> row)
    {
        if (converter.Options.SourceIccProfile is null)
        {
            throw new InvalidOperationException("Source ICC profile is missing.");
        }

        if (converter.Options.TargetIccProfile is null)
        {
            throw new InvalidOperationException("Target ICC profile is missing.");
        }

        // The fourth component of an RGBA pixel is opacity. A four-channel profile
        // instead treats that position as color data. Supply 1 for the fourth profile
        // input and retain the original opacity in the row.
        ColorProfileConverterExtensionsIcc.IccTransform transform = converter.GetIccTransform();
        transform.Converter.Convert(row, row, false);
    }
}
