// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Shuffle;

namespace SixLabors.ImageSharp.PixelFormats.Operations;

/// <content>
/// Converts between codec planes and stored pixels without changing the RGB encoding.
/// </content>
internal static partial class PixelOperations
{
    /// <summary>
    /// Packs straight RGB bytes and optional alpha. Writes one pixel per red sample.
    /// </summary>
    /// <typeparam name="TPixel">The destination format.</typeparam>
    /// <param name="configuration">The codec configuration.</param>
    /// <param name="red">The red samples.</param>
    /// <param name="green">The green samples.</param>
    /// <param name="blue">The blue samples.</param>
    /// <param name="destination">The destination row.</param>
    /// <param name="alpha">The alpha samples. An empty span means opaque.</param>
    public static void PackFromRgbPlanes<TPixel>(
        Configuration configuration,
        ReadOnlySpan<byte> red,
        ReadOnlySpan<byte> green,
        ReadOnlySpan<byte> blue,
        Span<TPixel> destination,
        ReadOnlySpan<byte> alpha = default)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Guard.IsTrue(green.Length == red.Length, nameof(green), "Green must have one sample per pixel.");
        Guard.IsTrue(blue.Length == red.Length, nameof(blue), "Blue must have one sample per pixel.");
        Guard.IsTrue(alpha.IsEmpty || alpha.Length == red.Length, nameof(alpha), "Alpha must have one sample per pixel.");
        Guard.DestinationShouldNotBeTooShort(red, destination, nameof(destination));

        PixelOperations<TPixel> writer = PixelOperations<TPixel>.Instance;
        destination = destination[..red.Length];

        // Without an alpha plane, the RGB kernel supplies opaque alpha only in slot 3.
        // With an alpha plane, the shuffle can put alpha in any slot. For associated storage, use the conversion below.
        if (writer.Encoding == ComponentEncoding.Unorm8 && WriteOrder<TPixel>.HasRgb &&
            (alpha.IsEmpty ? ReadOrder<TPixel>.AlphaIndex == 3 : !PixelOperations<TPixel>.IsAssociated))
        {
            // Shuffle the spans once. For ARGB, the kernel receives the alpha, red, green and blue planes in that order.
            ComponentShuffle<WriteOrder<TPixel>>.Invoke(ref red, ref green, ref blue, ref alpha);
            if (UnsignedPixelOperations<TPixel>.Channels == 3)
            {
                SimdUtils.PackFromRgbPlanes(red, green, blue, MemoryMarshal.Cast<TPixel, Rgb24>(destination));
            }
            else if (alpha.IsEmpty)
            {
                SimdUtils.PackFromRgbPlanes(red, green, blue, MemoryMarshal.Cast<TPixel, Rgba32>(destination));
            }
            else
            {
                SimdUtils.PackFromRgbaPlanes(red, green, blue, alpha, MemoryMarshal.Cast<TPixel, Rgba32>(destination));
            }

            return;
        }

        // Reuse one block for the row. The storage conversion handles component order, precision and association.
        InlineArray64<Rgba32> buffer = default;
        Span<Rgba32> block = buffer;
        for (int offset = 0; offset < red.Length;)
        {
            int count = Math.Min(block.Length, red.Length - offset);
            Span<Rgba32> pixels = block[..count];
            if (alpha.IsEmpty)
            {
                SimdUtils.PackFromRgbPlanes(red.Slice(offset, count), green.Slice(offset, count), blue.Slice(offset, count), pixels);
            }
            else
            {
                SimdUtils.PackFromRgbaPlanes(
                    red.Slice(offset, count),
                    green.Slice(offset, count),
                    blue.Slice(offset, count),
                    alpha.Slice(offset, count),
                    pixels);
            }

            ConvertPixels(configuration, pixels, destination.Slice(offset, count), PixelOperations<Rgba32>.Instance, writer);
            offset += count;
        }
    }

    /// <summary>
    /// Interleaves normalized float planes. The source supplies the alpha representation.
    /// </summary>
    /// <typeparam name="TPixel">The destination format.</typeparam>
    /// <param name="configuration">The codec configuration.</param>
    /// <param name="red">The red samples.</param>
    /// <param name="green">The green samples.</param>
    /// <param name="blue">The blue samples.</param>
    /// <param name="alpha">The alpha samples. An empty span means opaque.</param>
    /// <param name="destination">The destination row.</param>
    /// <param name="representation">The alpha representation of the input samples.</param>
    public static void PackFromNormalizedFloatPlanes<TPixel>(
        Configuration configuration,
        ReadOnlySpan<float> red,
        ReadOnlySpan<float> green,
        ReadOnlySpan<float> blue,
        ReadOnlySpan<float> alpha,
        Span<TPixel> destination,
        PixelAlphaRepresentation representation)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Guard.IsTrue(green.Length == red.Length, nameof(green), "Green must have one sample per pixel.");
        Guard.IsTrue(blue.Length == red.Length, nameof(blue), "Blue must have one sample per pixel.");
        Guard.IsTrue(alpha.IsEmpty || alpha.Length == red.Length, nameof(alpha), "Alpha must have one sample per pixel.");
        Guard.DestinationShouldNotBeTooShort(red, destination, nameof(destination));

        PixelOperations<TPixel> writer = PixelOperations<TPixel>.Instance;
        PixelVectorRepresentation mode = representation == PixelAlphaRepresentation.Associated
            ? PixelVectorRepresentation.AssociatedNormalized
            : PixelVectorRepresentation.UnassociatedNormalized;

        // Keep extended RGB in floats until the destination applies its own range and rounding rules.
        InlineArray64<Vector4> buffer = default;
        Span<Vector4> block = buffer;
        for (int offset = 0; offset < red.Length;)
        {
            int count = Math.Min(block.Length, red.Length - offset);
            Span<Vector4> vectors = block[..count];
            SimdUtils.InterleaveFloatPlanes(
                red.Slice(offset, count),
                green.Slice(offset, count),
                blue.Slice(offset, count),
                alpha.IsEmpty ? default : alpha.Slice(offset, count),
                vectors);

            writer.FromVector4Core(configuration, vectors, destination.Slice(offset, count), mode, false);
            offset += count;
        }
    }

    /// <summary>
    /// Writes straight RGB as floats in the range [0, 255]. Each plane receives one sample per source pixel.
    /// </summary>
    /// <typeparam name="TPixel">The source format.</typeparam>
    /// <param name="configuration">The codec configuration.</param>
    /// <param name="source">The stored pixels.</param>
    /// <param name="red">The red destination plane.</param>
    /// <param name="green">The green destination plane.</param>
    /// <param name="blue">The blue destination plane.</param>
    public static void UnpackToRgb24FloatPlanes<TPixel>(
        Configuration configuration,
        ReadOnlySpan<TPixel> source,
        Span<float> red,
        Span<float> green,
        Span<float> blue)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Guard.DestinationShouldNotBeTooShort(source, red, nameof(red));
        Guard.DestinationShouldNotBeTooShort(source, green, nameof(green));
        Guard.DestinationShouldNotBeTooShort(source, blue, nameof(blue));

        PixelOperations<TPixel> reader = PixelOperations<TPixel>.Instance;
        if (reader.Encoding == ComponentEncoding.Unorm8 && WriteOrder<TPixel>.HasRgb && UnsignedPixelOperations<TPixel>.Channels == 3)
        {
            // Give each stored slot its output plane. For GBR the slots write to green, blue and red.
            // The fourth slot stays empty because this layout contains exactly three colors.
            Span<float> unused = default;
            ComponentShuffle<WriteOrder<TPixel>>.Invoke(ref red, ref green, ref blue, ref unused);

            // JPEG pads each output plane after conversion. Leave those extra samples untouched.
            SimdUtils.UnpackToRgbPlanes(
                MemoryMarshal.Cast<TPixel, Rgb24>(source),
                red[..source.Length],
                green[..source.Length],
                blue[..source.Length]);

            return;
        }

        // Use the same byte precision as the direct path. Convert each block to straight RGB before the split.
        InlineArray64<Rgb24> buffer = default;
        Span<Rgb24> block = buffer;
        for (int offset = 0; offset < source.Length;)
        {
            int count = Math.Min(block.Length, source.Length - offset);
            Span<Rgb24> pixels = block[..count];
            ConvertPixels(configuration, source.Slice(offset, count), pixels, reader, PixelOperations<Rgb24>.Instance);
            SimdUtils.UnpackToRgbPlanes(pixels, red.Slice(offset, count), green.Slice(offset, count), blue.Slice(offset, count));
            offset += count;
        }
    }
}
