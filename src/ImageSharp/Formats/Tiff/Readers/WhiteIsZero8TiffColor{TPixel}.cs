// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Numerics.Tensors;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Tiff.Readers;

/// <summary>
/// Implements the 'WhiteIsZero' photometric interpretation (optimized for 8-bit grayscale images).
/// </summary>
/// <typeparam name="TPixel">The type of pixel format.</typeparam>
internal class WhiteIsZero8TiffColor<TPixel> : TiffBaseColorDecoder<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly Configuration configuration;

    /// <summary>
    /// Initializes a new instance of the <see cref="WhiteIsZero8TiffColor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The image configuration.</param>
    public WhiteIsZero8TiffColor(Configuration configuration) => this.configuration = configuration;

    /// <inheritdoc/>
    public override void Decode(ReadOnlySpan<byte> data, Buffer2D<TPixel> pixels, int left, int top, int width, int height)
    {
        // WhiteIsZero stores white as 0 and black as 255. Invert the bytes to get L8 samples.
        // Group several SIMD loads in each call to the pixel converter. Reuse the block across rows.
        InlineArray256<byte> byteBuffer = default;
        Span<byte> inverted = byteBuffer;
        int offset = 0;
        Span<Vector4> vectors = this.GetColorBuffer(this.configuration, width, []);

        for (int y = top; y < top + height; y++)
        {
            // Encoded samples start at offset zero for this region. left and top locate it in the destination image.
            Span<TPixel> pixelRow = pixels.DangerousGetRowSpan(y).Slice(left, width);

            for (int x = 0; x < width; x += inverted.Length)
            {
                int count = Math.Min(inverted.Length, width - x);

                // The shared operation selects the supported SIMD width and handles short tails and scalar hardware.
                TensorPrimitives.OnesComplement(data.Slice(offset, count), inverted[..count]);

                // The bulk pixel API owns destination packing and alpha. Only the initialized prefix reaches that API.
                ReadOnlySpan<L8> samples = MemoryMarshal.Cast<byte, L8>(inverted[..count]);

                if (!this.TryStoreColorPixels(this.configuration, samples, vectors, x))
                {
                    PixelOperations<TPixel>.Instance.From(this.configuration, samples, pixelRow.Slice(x, count));
                }

                offset += count;
            }

            this.CompleteColorRow(this.configuration, vectors, pixelRow, PixelAlphaRepresentation.None);
        }
    }
}
