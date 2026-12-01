// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Formats.Webp.ColorConverters;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Converts the pixels of an image region to the Y, U, V planes and the alpha plane that the lossy encoder reads.
/// </summary>
/// <typeparam name="TPixel">The source pixel format.</typeparam>
internal sealed class RgbToYuvConverter<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <summary>
    /// The pixel conversion configuration.
    /// </summary>
    private readonly Configuration configuration;

    /// <summary>
    /// The allocator for temporary row storage and the alpha plane.
    /// </summary>
    private readonly MemoryAllocator memoryAllocator;

    /// <summary>
    /// The return transform from sRGB to the encoded RGB profile, or null when no transform is required.
    /// </summary>
    private readonly ColorProfileConverter? converter;

    /// <summary>
    /// A value indicating whether pixels with zero alpha are encoded with all components set to zero.
    /// </summary>
    private readonly bool clearTransparentPixels;

    /// <summary>
    /// The converter that turns BGRA rows into the Y, U and V planes.
    /// </summary>
    private readonly WebpColorConverterBase colorConverter = WebpColorConverterBase.GetConverter(WebpColorType.Yuv);

    /// <summary>
    /// Initializes a new instance of the <see cref="RgbToYuvConverter{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The pixel conversion configuration.</param>
    /// <param name="memoryAllocator">The allocator for temporary row storage and the alpha plane.</param>
    /// <param name="converter">The return transform from sRGB to the encoded RGB profile, or null.</param>
    /// <param name="clearTransparentPixels">Whether pixels with zero alpha are encoded with all components set to zero.</param>
    public RgbToYuvConverter(Configuration configuration, MemoryAllocator memoryAllocator, ColorProfileConverter? converter, bool clearTransparentPixels)
    {
        this.configuration = configuration;
        this.memoryAllocator = memoryAllocator;
        this.converter = converter;
        this.clearTransparentPixels = clearTransparentPixels;
    }

    /// <summary>
    /// Converts an image region to full-resolution luma and half-resolution chroma planes.
    /// The same pass extracts the full-resolution alpha plane when the region is non-opaque.
    /// </summary>
    /// <param name="frame">The source image region.</param>
    /// <param name="vectors">Reusable straight RGBA row scratch, empty when no transform and no clear is required.</param>
    /// <param name="y">The full-resolution luma plane. A row of the region is the start of a plane row.</param>
    /// <param name="u">The half-resolution U plane.</param>
    /// <param name="v">The half-resolution V plane.</param>
    /// <returns>
    /// The alpha plane with the size of the region when any source pixel is non-opaque; otherwise, null.
    /// The caller owns and disposes the alpha plane.
    /// </returns>
    public Buffer2D<byte>? Convert(Buffer2DRegion<TPixel> frame, Span<Vector4> vectors, Buffer2D<byte> y, Buffer2D<byte> u, Buffer2D<byte> v)
    {
        MemoryAllocator memoryAllocator = this.memoryAllocator;
        WebpColorConverterBase colorConverter = this.colorConverter;
        Configuration configuration = this.configuration;
        ColorProfileConverter? converter = this.converter;
        bool clear = this.clearTransparentPixels;
        int width = frame.Width;
        int height = frame.Height;
        int uvWidth = (width + 1) >> 1;

        // Reuse two BGRA source rows. As in the JPEG encoder, one converter call for each row pair does all color math.
        using IMemoryOwner<Bgra32> bgraRow0Buffer = memoryAllocator.Allocate<Bgra32>(width);
        using IMemoryOwner<Bgra32> bgraRow1Buffer = memoryAllocator.Allocate<Bgra32>(width);
        Span<Bgra32> bgraRow0 = bgraRow0Buffer.GetSpan()[..width];
        Span<Bgra32> bgraRow1 = bgraRow1Buffer.GetSpan()[..width];
        int uvRowIndex = 0;
        int rowIndex;

        // The alpha plane is allocated at the first non-opaque row, so an opaque image needs no plane. Until then, the alpha
        // values of the current rows go to this scratch, because the extraction also gives the opaque result.
        using IMemoryOwner<byte> alphaRowsBuffer = memoryAllocator.Allocate<byte>(2 * width);
        Span<byte> alphaRows = alphaRowsBuffer.GetSpan();
        Buffer2D<byte>? alphaBuffer = null;

        try
        {
            for (rowIndex = 0; rowIndex < height - 1; rowIndex += 2)
            {
                WebpColorConverterBase.ConvertSourceToBgra(configuration, frame.DangerousGetRowSpan(rowIndex), converter, clear, vectors, bgraRow0);
                WebpColorConverterBase.ConvertSourceToBgra(configuration, frame.DangerousGetRowSpan(rowIndex + 1), converter, clear, vectors, bgraRow1);

                // Both rows contribute to each chroma sample; transparency in either row requires alpha-weighted resampling.
                Span<byte> alphaRow0 = alphaBuffer is null ? alphaRows[..width] : alphaBuffer.DangerousGetRowSpan(rowIndex);
                Span<byte> alphaRow1 = alphaBuffer is null ? alphaRows[width..] : alphaBuffer.DangerousGetRowSpan(rowIndex + 1);
                bool row0Opaque = AlphaEncoder.ExtractAlpha(bgraRow0, alphaRow0);
                bool row1Opaque = AlphaEncoder.ExtractAlpha(bgraRow1, alphaRow1);
                bool rowsHaveAlpha = !(row0Opaque && row1Opaque);
                if (rowsHaveAlpha && alphaBuffer is null)
                {
                    alphaBuffer = memoryAllocator.Allocate2D<byte>(width, height);

                    // All earlier rows are opaque, so each of their alpha values is 255.
                    for (int r = 0; r < rowIndex; r++)
                    {
                        alphaBuffer.DangerousGetRowSpan(r).Fill(byte.MaxValue);
                    }

                    alphaRow0.CopyTo(alphaBuffer.DangerousGetRowSpan(rowIndex));
                    alphaRow1.CopyTo(alphaBuffer.DangerousGetRowSpan(rowIndex + 1));
                }

                colorConverter.ConvertFromRgb(
                    bgraRow0,
                    bgraRow1,
                    rowsHaveAlpha,
                    y.DangerousGetRowSpan(rowIndex)[..width],
                    y.DangerousGetRowSpan(rowIndex + 1)[..width],
                    u.DangerousGetRowSpan(uvRowIndex)[..uvWidth],
                    v.DangerousGetRowSpan(uvRowIndex)[..uvWidth]);

                uvRowIndex++;
            }

            // Repeat the final row when height is odd so chroma still receives a complete 2x2 sample group.
            if ((height & 1) != 0)
            {
                WebpColorConverterBase.ConvertSourceToBgra(configuration, frame.DangerousGetRowSpan(rowIndex), converter, clear, vectors, bgraRow0);

                Span<byte> rowAlpha = alphaBuffer is null ? alphaRows[..width] : alphaBuffer.DangerousGetRowSpan(rowIndex);
                bool rowOpaque = AlphaEncoder.ExtractAlpha(bgraRow0, rowAlpha);
                if (!rowOpaque && alphaBuffer is null)
                {
                    alphaBuffer = memoryAllocator.Allocate2D<byte>(width, height);

                    // All earlier rows are opaque, so each of their alpha values is 255.
                    for (int r = 0; r < rowIndex; r++)
                    {
                        alphaBuffer.DangerousGetRowSpan(r).Fill(byte.MaxValue);
                    }

                    rowAlpha.CopyTo(alphaBuffer.DangerousGetRowSpan(rowIndex));
                }

                // The final row is both rows of its chroma groups, and only its first luma row is output.
                colorConverter.ConvertFromRgb(
                    bgraRow0,
                    bgraRow0,
                    !rowOpaque,
                    y.DangerousGetRowSpan(rowIndex)[..width],
                    default,
                    u.DangerousGetRowSpan(uvRowIndex)[..uvWidth],
                    v.DangerousGetRowSpan(uvRowIndex)[..uvWidth]);
            }
        }
        catch
        {
            // The caller owns the alpha plane only after this method returns. A row conversion can throw after
            // the allocation, for example in the ICC transform, so dispose the plane here.
            alphaBuffer?.Dispose();
            throw;
        }

        return alphaBuffer;
    }
}
