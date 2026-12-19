// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing.Processors.Dithering;

namespace SixLabors.ImageSharp.Processing.Processors.Quantization;

/// <summary>
/// Contains utility methods for <see cref="IQuantizer{TPixel}"/> instances.
/// </summary>
public static class QuantizerUtilities
{
    /// <summary>
    /// Performs a deep clone the <see cref="QuantizerOptions"/> instance and optionally mutates the clone.
    /// </summary>
    /// <param name="options">The <see cref="QuantizerOptions"/> instance to clone.</param>
    /// <param name="mutate">An optional delegate to mutate the cloned instance.</param>
    /// <returns>The cloned <see cref="QuantizerOptions"/> instance.</returns>
    public static QuantizerOptions DeepClone(this QuantizerOptions options, Action<QuantizerOptions>? mutate)
    {
        QuantizerOptions clone = options.DeepClone();
        mutate?.Invoke(clone);
        return clone;
    }

    /// <summary>
    /// Determines if transparent pixels can be replaced based on the specified color mode and pixel type.
    /// </summary>
    /// <typeparam name="TPixel">The type of the pixel.</typeparam>
    /// <param name="threshold">The alpha threshold used to determine if a pixel is transparent.</param>
    /// <returns>Returns true if transparent pixels can be replaced; otherwise, false.</returns>
    public static bool ShouldReplacePixelsByAlphaThreshold<TPixel>(float threshold)
        where TPixel : unmanaged, IPixel<TPixel>
        => threshold > 0 && TPixel.GetPixelTypeInfo().AlphaRepresentation != PixelAlphaRepresentation.None;

    /// <summary>
    /// Replaces pixels in a span with fully transparent pixels based on an alpha threshold.
    /// </summary>
    /// <param name="source">A span of color vectors that will be checked for transparency and potentially modified.</param>
    /// <param name="threshold">The alpha threshold used to determine if a pixel is transparent.</param>
    public static void ReplacePixelsByAlphaThreshold(Span<Vector4> source, float threshold)
    {
        if (Vector512.IsHardwareAccelerated && source.Length >= 4)
        {
            Vector512<float> threshold512 = Vector512.Create(threshold);
            Span<Vector512<float>> source512 = MemoryMarshal.Cast<Vector4, Vector512<float>>(source);
            for (int i = 0; i < source512.Length; i++)
            {
                ref Vector512<float> v = ref source512[i];

                // Do `vector < threshold`
                Vector512<float> mask = Vector512.LessThan(v, threshold512);

                // Replicate the result for W to all elements (is AllBitsSet if the W was less than threshold and Zero otherwise)
                mask = Vector512.Shuffle(mask, Vector512.Create(3, 3, 3, 3, 7, 7, 7, 7, 11, 11, 11, 11, 15, 15, 15, 15));

                // Use the mask to select the replacement vector
                // (replacement & mask) | (v512 & ~mask)
                v = Vector512.ConditionalSelect(mask, Vector512<float>.Zero, v);
            }

            int m = Numerics.Modulo4(source.Length);
            if (m != 0)
            {
                for (int i = source.Length - m; i < source.Length; i++)
                {
                    if (source[i].W < threshold)
                    {
                        source[i] = Vector4.Zero;
                    }
                }
            }
        }
        else if (Vector256.IsHardwareAccelerated && source.Length >= 2)
        {
            Vector256<float> threshold256 = Vector256.Create(threshold);
            Span<Vector256<float>> source256 = MemoryMarshal.Cast<Vector4, Vector256<float>>(source);
            for (int i = 0; i < source256.Length; i++)
            {
                ref Vector256<float> v = ref source256[i];

                // Do `vector < threshold`
                Vector256<float> mask = Vector256.LessThan(v, threshold256);

                // Replicate the result for W to all elements (is AllBitsSet if the W was less than threshold and Zero otherwise)
                mask = Vector256.Shuffle(mask, Vector256.Create(3, 3, 3, 3, 7, 7, 7, 7));

                // Use the mask to select the replacement vector
                // (replacement & mask) | (v256 & ~mask)
                v = Vector256.ConditionalSelect(mask, Vector256<float>.Zero, v);
            }

            int m = Numerics.Modulo2(source.Length);
            if (m != 0)
            {
                for (int i = source.Length - m; i < source.Length; i++)
                {
                    if (source[i].W < threshold)
                    {
                        source[i] = Vector4.Zero;
                    }
                }
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            Vector128<float> threshold128 = Vector128.Create(threshold);

            for (int i = 0; i < source.Length; i++)
            {
                ref Vector4 v = ref source[i];
                Vector128<float> v128 = v.AsVector128();

                // Do `vector < threshold`
                Vector128<float> mask = Vector128.LessThan(v128, threshold128);

                // Replicate the result for W to all elements (is AllBitsSet if the W was less than threshold and Zero otherwise)
                mask = Vector128.Shuffle(mask, Vector128.Create(3, 3, 3, 3));

                // Use the mask to select the replacement vector
                // (replacement & mask) | (v128 & ~mask)
                v = Vector128.ConditionalSelect(mask, Vector128<float>.Zero, v128).AsVector4();
            }
        }
        else
        {
            for (int i = 0; i < source.Length; i++)
            {
                if (source[i].W < threshold)
                {
                    source[i] = Vector4.Zero;
                }
            }
        }
    }

    /// <summary>
    /// Helper method for throwing an exception when a frame quantizer palette has
    /// been requested but not built yet.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="palette">The frame quantizer palette.</param>
    /// <exception cref="InvalidOperationException">
    /// The palette has not been built via <see cref="IQuantizer{TPixel}.AddPaletteColors(in Buffer2DRegion{TPixel})"/>
    /// </exception>
    [MethodImpl(InliningOptions.ColdPath)]
    public static void CheckPaletteState<TPixel>(in ReadOnlyMemory<TPixel> palette)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (palette.IsEmpty)
        {
            throw new InvalidOperationException("Frame Quantizer palette has not been built.");
        }
    }

    /// <summary>
    /// Execute both steps of the quantization.
    /// </summary>
    /// <param name="quantizer">The pixel specific quantizer.</param>
    /// <param name="source">The source image frame to quantize.</param>
    /// <param name="bounds">The bounds within the frame to quantize.</param>
    /// <typeparam name="TPixel">The pixel type.</typeparam>
    /// <returns>
    /// A <see cref="IndexedImageFrame{TPixel}"/> representing a quantized version of the source frame pixels.
    /// </returns>
    public static IndexedImageFrame<TPixel> BuildPaletteAndQuantizeFrame<TPixel>(
        this IQuantizer<TPixel> quantizer,
        ImageFrame<TPixel> source,
        Rectangle bounds)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Guard.NotNull(quantizer, nameof(quantizer));
        Guard.NotNull(source, nameof(source));

        Rectangle interest = Rectangle.Intersect(source.Bounds, bounds);
        Buffer2DRegion<TPixel> region = source.PixelBuffer.GetRegion(interest);

        quantizer.AddPaletteColors(in region);
        return quantizer.QuantizeFrame(source, bounds);
    }

    /// <summary>
    /// Quantizes an image frame and return the resulting output pixels.
    /// </summary>
    /// <typeparam name="TFrameQuantizer">The type of frame quantizer.</typeparam>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="quantizer">The pixel specific quantizer.</param>
    /// <param name="source">The source image frame to quantize.</param>
    /// <param name="bounds">The bounds within the frame to quantize.</param>
    /// <returns>
    /// A <see cref="IndexedImageFrame{TPixel}"/> representing a quantized version of the source frame pixels.
    /// </returns>
    public static IndexedImageFrame<TPixel> QuantizeFrame<TFrameQuantizer, TPixel>(
        ref TFrameQuantizer quantizer,
        ImageFrame<TPixel> source,
        Rectangle bounds)
        where TFrameQuantizer : struct, IQuantizer<TPixel>
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Guard.NotNull(source, nameof(source));
        Rectangle interest = Rectangle.Intersect(source.Bounds, bounds);

        IndexedImageFrame<TPixel> destination = new(
            quantizer.Configuration,
            interest.Width,
            interest.Height,
            quantizer.Palette);

        try
        {
            // A dither can change neighboring pixels. The clone keeps frame coordinates so the same bounds
            // apply to the original and the writable copy. Only the index buffer starts at the origin of the region.
            using ImageFrame<TPixel>? clone = quantizer.Options.Dither is null ? null : source.Clone(quantizer.Configuration);
            SecondPass(ref quantizer, clone ?? source, destination, interest);
            return destination;
        }
        catch
        {
            destination.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Adds colors to the quantized palette from the given pixel regions.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="quantizer">The pixel specific quantizer.</param>
    /// <param name="pixelSamplingStrategy">The pixel sampling strategy.</param>
    /// <param name="source">The source image to sample from.</param>
    public static void BuildPalette<TPixel>(
        this IQuantizer<TPixel> quantizer,
        IPixelSamplingStrategy pixelSamplingStrategy,
        Image<TPixel> source)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        foreach (Buffer2DRegion<TPixel> region in pixelSamplingStrategy.EnumeratePixelRegions(source))
        {
            quantizer.AddPaletteColors(in region);
        }
    }

    /// <summary>
    /// Adds colors to the quantized palette from the given pixel regions.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="quantizer">The pixel specific quantizer.</param>
    /// <param name="pixelSamplingStrategy">The pixel sampling strategy.</param>
    /// <param name="source">The source image frame to sample from.</param>
    public static void BuildPalette<TPixel>(
        this IQuantizer<TPixel> quantizer,
        IPixelSamplingStrategy pixelSamplingStrategy,
        ImageFrame<TPixel> source)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        foreach (Buffer2DRegion<TPixel> region in pixelSamplingStrategy.EnumeratePixelRegions(source))
        {
            quantizer.AddPaletteColors(in region);
        }
    }

    /// <summary>
    /// Gets the color to add to a palette sum. The tree and the histogram both use byte units.
    /// </summary>
    /// <param name="color">The stored palette key.</param>
    /// <param name="linear">The linear samples, or an empty span for encoded samples.</param>
    /// <param name="index">The sample index in the current block.</param>
    /// <returns>The selected RGB values and the alpha byte from the palette key.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    internal static Vector4 GetPaletteSample(Rgba32 color, ReadOnlySpan<Vector4> linear, int index)
    {
        if (linear.IsEmpty)
        {
            return new Vector4(color.R, color.G, color.B, color.A);
        }

        // Linear RGB uses the same scale as the byte keys but keeps fractional values.
        // The alpha byte stays the same in both color spaces.
        Vector4 sample = linear[index] * byte.MaxValue;
        sample.W = color.A;
        return sample;
    }

    /// <summary>
    /// Supplies encoded palette keys and the corresponding colors to the palette builder.
    /// </summary>
    /// <typeparam name="TFrameQuantizer">The frame quantizer.</typeparam>
    /// <typeparam name="TPixelSource">The source format.</typeparam>
    /// <typeparam name="TDelegate">The operation that adds the samples to the palette.</typeparam>
    /// <param name="quantizer">The quantizer that owns the processing options.</param>
    /// <param name="source">The source region.</param>
    /// <param name="rowDelegate">The palette operation.</param>
    internal static void AddPaletteColors<TFrameQuantizer, TPixelSource, TDelegate>(
        ref TFrameQuantizer quantizer,
        in Buffer2DRegion<TPixelSource> source,
        in TDelegate rowDelegate)
        where TFrameQuantizer : struct, IQuantizer<TPixelSource>
        where TPixelSource : unmanaged, IPixel<TPixelSource>
        where TDelegate : struct, IQuantizingPixelRowDelegate<Rgba32>
    {
        Configuration configuration = quantizer.Configuration;
        float threshold = quantizer.Options.TransparencyThreshold;
        TransparentColorMode mode = quantizer.Options.TransparentColorMode;

        bool replaceByThreshold = ShouldReplacePixelsByAlphaThreshold<TPixelSource>(threshold);
        bool replaceTransparent = EncodingUtilities.ShouldReplaceTransparentPixels<TPixelSource>(mode);
        bool replace = replaceByThreshold || replaceTransparent;
        bool compand = configuration.Compand;
        PixelOperations<TPixelSource> sourceOperations = PixelOperations<TPixelSource>.Instance;

        // The sampling strategy can supply a single row per call. Reuse fixed blocks so a sampled
        // row needs neither a buffer rental nor a copy of the configuration.
        InlineArray64<Rgba32> keyBuffer = default;
        InlineArray64<Vector4> vectorBuffer = default;
        Span<Rgba32> keys = keyBuffer;
        Span<Vector4> vectors = vectorBuffer;
        for (int y = 0; y < source.Height; y++)
        {
            ReadOnlySpan<TPixelSource> row = source.DangerousGetRowSpan(y);
            while (!row.IsEmpty)
            {
                int count = Math.Min(row.Length, keys.Length);
                Span<Rgba32> colors = keys[..count];
                Span<Vector4> samples = vectors[..count];

                // The palette builder and the final lookup need identical keys. A conversion to float can
                // discard low bits from a 32-bit channel and change the nearest byte.
                sourceOperations.To(configuration, row[..count], colors);
                if (compand || replace)
                {
                    sourceOperations.ToVector4Core(configuration, row[..count], samples, PixelVectorRepresentation.UnassociatedNormalized, compand);
                }

                if (replace)
                {
                    ClearTransparentSamples(samples, replaceByThreshold, threshold);

                    // The source alpha can have more precision than the key. Apply the threshold to that alpha
                    // and change only the keys that the mask selects.
                    for (int i = 0; i < count; i++)
                    {
                        if (samples[i].W == 0F)
                        {
                            colors[i] = default;
                        }
                    }
                }

                rowDelegate.Invoke(colors, compand ? samples : []);
                row = row[count..];
            }
        }
    }

    /// <summary>
    /// Clears transparent samples in both passes. A positive threshold takes precedence over exact zero.
    /// </summary>
    /// <param name="samples">The straight colors and their source alpha values.</param>
    /// <param name="replaceByThreshold">Whether to compare alpha with the configured threshold.</param>
    /// <param name="threshold">The minimum alpha to retain.</param>
    private static void ClearTransparentSamples(Span<Vector4> samples, bool replaceByThreshold, float threshold)
    {
        if (replaceByThreshold)
        {
            ReplacePixelsByAlphaThreshold(samples, threshold);
        }
        else
        {
            EncodingUtilities.ReplaceTransparentPixels(samples);
        }
    }

    /// <summary>
    /// Maps each pixel to the palette, with optional alpha cleanup and dithering.
    /// </summary>
    /// <typeparam name="TFrameQuantizer">The quantizer for this frame.</typeparam>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <param name="quantizer">The quantizer with the resolved palette.</param>
    /// <param name="source">The source frame, or its writable clone for dithering.</param>
    /// <param name="destination">The output palette indices.</param>
    /// <param name="bounds">The source region to quantize.</param>
    private static void SecondPass<TFrameQuantizer, TPixel>(
        ref TFrameQuantizer quantizer,
        ImageFrame<TPixel> source,
        IndexedImageFrame<TPixel> destination,
        Rectangle bounds)
        where TFrameQuantizer : struct, IQuantizer<TPixel>
        where TPixel : unmanaged, IPixel<TPixel>
    {
        float threshold = quantizer.Options.TransparencyThreshold;
        bool replaceByThreshold = ShouldReplacePixelsByAlphaThreshold<TPixel>(threshold);

        TransparentColorMode mode = quantizer.Options.TransparentColorMode;
        bool replaceTransparent = EncodingUtilities.ShouldReplaceTransparentPixels<TPixel>(mode);

        IDither? dither = quantizer.Options.Dither;
        Buffer2DRegion<TPixel> region = source.PixelBuffer.GetRegion(bounds);
        bool replace = replaceByThreshold || replaceTransparent;

        if (replace || dither is null)
        {
            Configuration configuration = quantizer.Configuration;
            PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
            TPixel transparent = replace
                ? operations.FromVector4WithoutCompanding(configuration, Vector4.Zero, PixelVectorRepresentation.UnassociatedNormalized)
                : default;

            using IMemoryOwner<Vector4>? owner = replace ? configuration.MemoryAllocator.Allocate<Vector4>(region.Width) : null;
            Span<Vector4> samples = owner is null ? [] : owner.GetSpan()[..region.Width];

            for (int y = 0; y < region.Height; y++)
            {
                Span<TPixel> row = region.DangerousGetRowSpan(y);
                if (replace)
                {
                    // Only alpha selects the pixels to clear. Keep the stored RGB values.
                    operations.ToVector4WithoutCompanding(configuration, row, samples, PixelVectorRepresentation.UnassociatedNormalized);
                    ClearTransparentSamples(samples, replaceByThreshold, threshold);
                }

                if (dither is null)
                {
                    // The palette builder used the original integer codes. A conversion through float here
                    // can change the lookup key for a 32-bit channel. Only selected pixels need a replacement.
                    Span<byte> indices = destination.GetWritablePixelRowSpanUnsafe(y);
                    for (int x = 0; x < indices.Length; x++)
                    {
                        TPixel pixel = replace && samples[x].W == 0F ? transparent : row[x];
                        indices[x] = quantizer.GetQuantizedColor(pixel, out _);
                    }
                }
                else
                {
                    // Only the dither path owns a writable clone.
                    for (int x = 0; x < row.Length; x++)
                    {
                        if (samples[x].W == 0F)
                        {
                            row[x] = transparent;
                        }
                    }
                }
            }
        }

        dither?.ApplyQuantizationDither(ref quantizer, source, destination, bounds);
    }
}
