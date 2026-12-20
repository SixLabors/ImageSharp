// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.
#nullable disable

using System.Buffers;
using System.Numerics;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Formats.Webp.ColorConverters;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.PixelFormats.Operations;

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Writes the reconstructed Y, U, V rows of the lossy decoder to the destination pixels.
/// </summary>
/// <remarks>
/// As in the JPEG decoder, the color converter makes one call for each row and does all color math, here including the
/// chroma interpolation. This type packs the converted planes into the destination pixel format.
/// </remarks>
/// <typeparam name="TPixel">The pixel format.</typeparam>
internal sealed class YuvToRgbConverter<TPixel> : IDisposable
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <summary>
    /// The pixel conversion configuration.
    /// </summary>
    private readonly Configuration configuration;

    /// <summary>
    /// The destination pixels.
    /// </summary>
    private readonly Buffer2DRegion<TPixel> pixels;

    /// <summary>
    /// The image width.
    /// </summary>
    private readonly int width;

    /// <summary>
    /// The decoded alpha plane, one row for each image row, or null when the image has no alpha. The caller owns it.
    /// </summary>
    private readonly Buffer2D<byte> alpha;

    /// <summary>
    /// The YCbCr converter.
    /// </summary>
    private readonly WebpColorConverterBase colorConverter;

    /// <summary>
    /// The selected source ICC converter, or null.
    /// </summary>
    private readonly ColorProfileConverter colorProfileConverter;

    /// <summary>
    /// The row scratch: three rows of one byte for each pixel.
    /// </summary>
    private readonly IMemoryOwner<byte> rows;

    /// <summary>
    /// The row scratch of the ICC path, or null when no ICC converter is selected.
    /// </summary>
    private readonly IMemoryOwner<Vector4> vectors;

    /// <summary>
    /// Initializes a new instance of the <see cref="YuvToRgbConverter{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The pixel conversion configuration.</param>
    /// <param name="memoryAllocator">The allocator for the row scratch.</param>
    /// <param name="pixels">The destination pixels.</param>
    /// <param name="width">The image width.</param>
    /// <param name="alpha">The decoded alpha plane, or null when the image has no alpha.</param>
    /// <param name="colorConverter">The YCbCr converter.</param>
    /// <param name="colorProfileConverter">The selected source ICC converter, or null.</param>
    public YuvToRgbConverter(
        Configuration configuration,
        MemoryAllocator memoryAllocator,
        Buffer2DRegion<TPixel> pixels,
        int width,
        Buffer2D<byte> alpha,
        WebpColorConverterBase colorConverter,
        ColorProfileConverter colorProfileConverter)
    {
        this.configuration = configuration;
        this.pixels = pixels;
        this.width = width;
        this.alpha = alpha;
        this.colorConverter = colorConverter;
        this.colorProfileConverter = colorProfileConverter;

        // Three rows of one byte for each pixel: the R, G, B planes, or the full-resolution U and V rows of the ICC path.
        this.rows = memoryAllocator.Allocate<byte>(3 * width);

        if (colorProfileConverter is not null)
        {
            this.vectors = memoryAllocator.Allocate<Vector4>(width);
        }
    }

    /// <summary>
    /// Gets the number of destination rows from the top that the writer wrote. The decoder writes the rows in order, so these rows have no gap.
    /// </summary>
    public int RowsWritten { get; private set; }

    /// <summary>
    /// Writes the one or two output rows between two chroma rows.
    /// </summary>
    /// <param name="y">The index of the first output row.</param>
    /// <param name="topY">The luma of the first output row.</param>
    /// <param name="bottomY">The luma of the second output row, or empty for a single output row.</param>
    /// <param name="topU">The preceding U chroma row.</param>
    /// <param name="topV">The preceding V chroma row.</param>
    /// <param name="curU">The current U chroma row.</param>
    /// <param name="curV">The current V chroma row.</param>
    public void WriteRows(
        int y,
        ReadOnlySpan<byte> topY,
        ReadOnlySpan<byte> bottomY,
        ReadOnlySpan<byte> topU,
        ReadOnlySpan<byte> topV,
        ReadOnlySpan<byte> curU,
        ReadOnlySpan<byte> curV)
    {
        // The first output row is nearer to the preceding chroma row, and the second output row to the current one.
        int w = this.width;
        this.WriteRow(y, topY[..w], topU, topV, curU, curV);
        this.RowsWritten = y + 1;
        if (!bottomY.IsEmpty)
        {
            this.WriteRow(y + 1, bottomY[..w], curU, curV, topU, topV);
            this.RowsWritten = y + 2;
        }
    }

    /// <summary>
    /// Converts one output row to its destination row.
    /// </summary>
    /// <param name="y">The row index.</param>
    /// <param name="luma">The luma samples.</param>
    /// <param name="nearU">The U chroma row nearer to the output row.</param>
    /// <param name="nearV">The V chroma row nearer to the output row.</param>
    /// <param name="farU">The other U chroma row.</param>
    /// <param name="farV">The other V chroma row.</param>
    private void WriteRow(int y, ReadOnlySpan<byte> luma, ReadOnlySpan<byte> nearU, ReadOnlySpan<byte> nearV, ReadOnlySpan<byte> farU, ReadOnlySpan<byte> farV)
    {
        int w = this.width;
        ReadOnlySpan<byte> alphaRow = this.alpha is null ? ReadOnlySpan<byte>.Empty : this.alpha.DangerousGetRowSpan(y);
        Span<byte> rowBuffer = this.rows.Memory.Span;

        if (this.colorProfileConverter is not null)
        {
            // The ICC path reads full-resolution chroma, so the chroma rows are interpolated first. The operator gives the
            // source profile components, and the ICC transform gives straight RGBA vectors. The vectors are straight, so
            // TPixel applies its own alpha representation.
            Span<byte> u = rowBuffer[..w];
            Span<byte> v = rowBuffer.Slice(w, w);
            ChromaUpsampler.Upsample(nearU, farU, u);
            ChromaUpsampler.Upsample(nearV, farV, v);
            Span<Vector4> vectorRow = this.vectors.Memory.Span[..w];
            this.colorConverter.ConvertToRgb(luma, u, v, alphaRow, this.colorProfileConverter, vectorRow);
            PixelOperations<TPixel>.Instance.FromVector4WithoutCompanding(
                this.configuration,
                vectorRow,
                this.pixels.DangerousGetRowSpan(y)[..w],
                PixelVectorRepresentation.UnassociatedNormalized);

            return;
        }

        // One converter call interpolates the chroma and converts the row to RGB planes.
        Span<byte> red = rowBuffer[..w];
        Span<byte> green = rowBuffer.Slice(w, w);
        Span<byte> blue = rowBuffer.Slice(2 * w, w);
        this.colorConverter.ConvertToRgb(luma, nearU, nearV, farU, farV, red, green, blue);

        PixelOperations.PackFromRgbPlanes(this.configuration, red, green, blue, this.pixels.DangerousGetRowSpan(y)[..w], alphaRow);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        this.rows.Dispose();
        this.vectors?.Dispose();
    }
}
