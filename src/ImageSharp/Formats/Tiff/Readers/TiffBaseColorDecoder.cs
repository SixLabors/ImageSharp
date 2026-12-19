// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.PixelFormats.Operations;

namespace SixLabors.ImageSharp.Formats.Tiff.Readers;

/// <summary>
/// Owns reusable color conversion rows for one TIFF strip or tile reader.
/// </summary>
internal abstract class TiffBaseColorDecoder : IDisposable
{
    private IMemoryOwner<Rgb>? rgbBuffer;
    private IMemoryOwner<Vector4>? vectorBuffer;
    private ColorProfileConverter? colorConverter;

    /// <summary>
    /// Gets a value indicating whether native RGB or grayscale samples require ICC conversion before destination packing.
    /// </summary>
    protected bool HasColorConverter => this.colorConverter is not null;

    /// <summary>
    /// Configures ICC conversion once when the decoder creates this ordinary RGB or grayscale reader.
    /// </summary>
    /// <param name="configuration">The image configuration.</param>
    /// <param name="profile">The frame's source profile.</param>
    public void ConfigureColorConversion(Configuration configuration, IccProfile? profile)
    {
        if (IccProfile.TryGetIccProfileForColorConversion(profile, out IccProfile? sourceProfile))
        {
            this.colorConverter = ColorProfileConverter.CreateForDecoding(sourceProfile, configuration.MemoryAllocator, false);
        }
    }

    /// <summary>
    /// Gets a full row for ICC conversion or a block for direct pixel conversion.
    /// </summary>
    /// <param name="configuration">The image configuration.</param>
    /// <param name="width">The decoded row width.</param>
    /// <param name="fallback">The existing stack buffer for direct pixel packing.</param>
    /// <returns>The reusable row or the supplied packing block.</returns>
    protected Span<Vector4> GetColorBuffer(Configuration configuration, int width, Span<Vector4> fallback)
        => this.HasColorConverter ? this.GetVectorBuffer(configuration.MemoryAllocator, width) : fallback;

    /// <summary>
    /// Selects a block in the floating ICC row, or reuses the start of the direct packing buffer.
    /// </summary>
    /// <param name="vectors">The row or bounded packing buffer.</param>
    /// <param name="offset">The horizontal position in the decoded row.</param>
    /// <param name="count">The number of pixels in this block.</param>
    /// <returns>The span that receives the decoded block.</returns>
    protected Span<Vector4> GetColorBlock(Span<Vector4> vectors, int offset, int count)
        => vectors.Slice(this.HasColorConverter ? offset : 0, count);

    /// <summary>
    /// Converts the source samples to straight RGBA for ICC conversion. The destination format can have less precision.
    /// </summary>
    /// <typeparam name="TPixel">The native storage pixel format.</typeparam>
    /// <param name="configuration">The image configuration.</param>
    /// <param name="source">The native pixel block.</param>
    /// <param name="vectors">The reusable ICC row.</param>
    /// <param name="offset">The horizontal position of this block.</param>
    /// <returns>True for a block in the ICC row. Otherwise, the caller converts the source samples directly.</returns>
    protected bool TryStoreColorPixels<TPixel>(Configuration configuration, ReadOnlySpan<TPixel> source, Span<Vector4> vectors, int offset)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (!this.HasColorConverter)
        {
            return false;
        }

        // ICC needs the source colors at their original precision. Conversion to the destination
        // format here can discard low bits or combine RGB into a single luminance value.
        PixelOperations<TPixel>.Instance.ToVector4WithoutCompanding(
            configuration,
            source,
            vectors.Slice(offset, source.Length),
            PixelVectorRepresentation.UnassociatedNormalized);

        return true;
    }

    /// <summary>
    /// Without ICC conversion, this method packs a normalized block directly.
    /// With ICC conversion, the block stays in the row until <see cref="CompleteColorRow{TPixel}"/> converts the full row.
    /// </summary>
    /// <typeparam name="TPixel">The destination pixel format.</typeparam>
    /// <param name="configuration">The image configuration.</param>
    /// <param name="vectors">The decoded component block.</param>
    /// <param name="destination">The destination pixels.</param>
    /// <param name="alphaRepresentation">The stored samples' alpha representation.</param>
    protected void StoreColorVectors<TPixel>(
        Configuration configuration,
        ReadOnlySpan<Vector4> vectors,
        Span<TPixel> destination,
        PixelAlphaRepresentation alphaRepresentation)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (!this.HasColorConverter)
        {
            // The TIFF samples determine whether RGB includes alpha. For an opaque block, both
            // alpha representations give the same RGB values because every alpha value is one.
            switch (alphaRepresentation)
            {
                case PixelAlphaRepresentation.Associated:
                    PixelOperations<TPixel>.Instance.FromVector4WithoutCompanding(
                        configuration,
                        vectors,
                        destination,
                        PixelVectorRepresentation.AssociatedNormalized);
                    break;
                case PixelAlphaRepresentation.Unassociated:
                    PixelOperations<TPixel>.Instance.FromVector4WithoutCompanding(
                        configuration,
                        vectors,
                        destination,
                        PixelVectorRepresentation.UnassociatedNormalized);
                    break;
                default:
                    PixelOperations<TPixel>.Instance.FromVector4WithoutCompanding(configuration, vectors, destination, PixelVectorRepresentation.Normalized);
                    break;
            }
        }
    }

    /// <summary>
    /// Converts the completed native row through ICC, then applies destination precision and alpha once.
    /// </summary>
    /// <typeparam name="TPixel">The destination pixel format.</typeparam>
    /// <param name="configuration">The image configuration.</param>
    /// <param name="vectors">The reusable floating row, or the direct packing buffer when ICC is absent.</param>
    /// <param name="destination">The destination row.</param>
    /// <param name="alphaRepresentation">The stored samples' alpha representation.</param>
    protected void CompleteColorRow<TPixel>(
        Configuration configuration,
        Span<Vector4> vectors,
        Span<TPixel> destination,
        PixelAlphaRepresentation alphaRepresentation)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (this.colorConverter is not null)
        {
            // ICC requires straight RGB. For associated samples, the converter divides RGB by alpha
            // before it limits the color values. Straight samples need only the limits here.
            if (alphaRepresentation != PixelAlphaRepresentation.Associated)
            {
                PixelOperations.Apply<PixelOperations.ClampOperator>(vectors, vectors);
            }

            this.colorConverter.Convert(configuration, vectors, destination, alphaRepresentation);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        this.rgbBuffer?.Dispose();
        this.vectorBuffer?.Dispose();
        this.rgbBuffer = null;
        this.vectorBuffer = null;
    }

    /// <summary>
    /// Gets reusable storage for a row of RGB color samples.
    /// </summary>
    /// <param name="allocator">The decoder memory allocator.</param>
    /// <param name="length">The number of samples in the current row.</param>
    /// <returns>A row span that remains valid until this reader is disposed.</returns>
    /// <remarks>
    /// The decoder processes a full-width strip or tile first. Later edge tiles can request a shorter row.
    /// The first request therefore determines the required capacity for this reader.
    /// </remarks>
    protected Span<Rgb> GetRgbBuffer(MemoryAllocator allocator, int length)
    {
        // Keep the row for the reader lifetime. Each strip or tile reuses the same allocator-owned storage.
        this.rgbBuffer ??= allocator.Allocate<Rgb>(length);
        return this.rgbBuffer.GetSpan()[..length];
    }

    /// <summary>
    /// Gets reusable storage for a row of four-component color samples.
    /// </summary>
    /// <param name="allocator">The decoder memory allocator.</param>
    /// <param name="length">The number of samples in the current row.</param>
    /// <returns>A row span that remains valid until this reader is disposed.</returns>
    /// <remarks>
    /// The decoder processes a full-width strip or tile first. Later edge tiles can request a shorter row.
    /// The first request therefore determines the required capacity for this reader.
    /// </remarks>
    protected Span<Vector4> GetVectorBuffer(MemoryAllocator allocator, int length)
    {
        // RGB and four-component rows have separate owners so neither requires a larger contiguous allocation.
        this.vectorBuffer ??= allocator.Allocate<Vector4>(length);
        return this.vectorBuffer.GetSpan()[..length];
    }
}
