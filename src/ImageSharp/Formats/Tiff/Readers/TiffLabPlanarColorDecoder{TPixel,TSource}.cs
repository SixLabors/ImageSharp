// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Formats.Tiff.ColorConverters;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Tiff.Readers;

/// <summary>
/// Decodes planar TIFF Lab samples through color profile conversion.
/// </summary>
/// <typeparam name="TPixel">The destination pixel format.</typeparam>
/// <typeparam name="TSource">The stored Lab sample format.</typeparam>
internal class TiffLabPlanarColorDecoder<TPixel, TSource> : TiffBasePlanarColorDecoder<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
    where TSource : struct, ITiffColorSource<float>
{
    private readonly Configuration configuration;
    private readonly TSource source;
    private readonly ColorProfileConverter converter;
    private readonly bool hasProfile;

    /// <summary>
    /// Initializes a new instance of the <see cref="TiffLabPlanarColorDecoder{TPixel, TSource}"/> class.
    /// </summary>
    /// <param name="configuration">The image configuration.</param>
    /// <param name="source">The planar Lab source.</param>
    /// <param name="metadata">The frame metadata.</param>
    /// <param name="allocator">The decoder memory allocator.</param>
    public TiffLabPlanarColorDecoder(Configuration configuration, TSource source, ImageFrameMetadata metadata, MemoryAllocator allocator)
    {
        this.configuration = configuration;
        this.source = source;
        ColorProfileConverter? iccConverter = IccProfile.TryGetIccProfileForColorConversion(metadata.IccProfile, out IccProfile? iccProfile)
            ? ColorProfileConverter.CreateForDecoding(iccProfile, allocator, false)
            : null;

        // If the profile is not usable, the same row conversion runs without ICC.
        this.converter = iccConverter ?? new ColorProfileConverter(new ColorConversionOptions { MemoryAllocator = allocator });
        this.hasProfile = this.converter.ShouldUseIccProfiles();
    }

    /// <inheritdoc />
    public override void Decode(IMemoryOwner<byte>[] data, Buffer2D<TPixel> pixels, int left, int top, int width, int height)
    {
        ReadOnlySpan<byte> lightness = data[0].GetSpan();
        ReadOnlySpan<byte> chromaA = data[1].GetSpan();
        ReadOnlySpan<byte> chromaB = data[2].GetSpan();

        // Lab and RGB each use three floats per pixel. The converter reads each block before overwriting it,
        // so both views can share this row.
        Span<Rgb> rgbRow = this.GetRgbBuffer(this.converter.Options.MemoryAllocator, width);
        Span<CieLab> labRow = MemoryMarshal.Cast<Rgb, CieLab>(rgbRow);
        InlineArray16<Vector4> vectorBuffer = default;
        Span<Vector4> vectors = vectorBuffer;
        int planarRowOffset = 0;

        for (int y = top; y < top + height; y++)
        {
            Span<TPixel> pixelRow = pixels.DangerousGetRowSpan(y).Slice(left, width);
            int byteCount = width * this.source.BytesPerPixel;
            TiffLabRowReader<TSource>.Read(
                lightness.Slice(planarRowOffset, byteCount),
                chromaA.Slice(planarRowOffset, byteCount),
                chromaB.Slice(planarRowOffset, byteCount),
                labRow,
                this.source);

            this.converter.Convert(labRow, rgbRow);

            for (int x = 0; x < width; x += vectors.Length)
            {
                int count = Math.Min(vectors.Length, width - x);
                Span<Vector4> block = vectors[..count];

                Rgb.ToScaledVector4(rgbRow.Slice(x, count), block);

                // ICC output is straight RGB; without ICC, retain the existing native-alpha packing path.
                if (this.hasProfile)
                {
                    PixelOperations<TPixel>.Instance.FromVector4WithoutCompanding(
                        this.configuration,
                        block,
                        pixelRow.Slice(x, count),
                        PixelVectorRepresentation.UnassociatedNormalized);
                }
                else
                {
                    PixelOperations<TPixel>.Instance.FromVector4WithoutCompanding(
                        this.configuration,
                        block,
                        pixelRow.Slice(x, count),
                        PixelVectorRepresentation.Normalized);
                }
            }

            planarRowOffset += byteCount;
        }
    }
}
