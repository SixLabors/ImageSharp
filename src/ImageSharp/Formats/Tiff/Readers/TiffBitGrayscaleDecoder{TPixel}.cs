// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Formats.Tiff.ColorConverters;
using SixLabors.ImageSharp.Formats.Tiff.Utils;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Tiff.Readers;

/// <summary>
/// Decodes byte-padded rows of bit-packed TIFF grayscale samples.
/// </summary>
/// <typeparam name="TPixel">The destination pixel format.</typeparam>
internal sealed class TiffBitGrayscaleDecoder<TPixel> : TiffBaseColorDecoder<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly Configuration configuration;
    private readonly ushort bitsPerSample;
    private readonly bool whiteIsZero;
    private readonly uint maximumCode;
    private readonly TiffGrayBitOperator colorOperator;

    /// <summary>
    /// Initializes a new instance of the <see cref="TiffBitGrayscaleDecoder{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The image configuration.</param>
    /// <param name="bitsPerSample">The stored grayscale bit depth.</param>
    /// <param name="whiteIsZero">Whether zero represents white.</param>
    public TiffBitGrayscaleDecoder(Configuration configuration, ushort bitsPerSample, bool whiteIsZero)
    {
        this.configuration = configuration;
        this.bitsPerSample = bitsPerSample;
        this.whiteIsZero = whiteIsZero;
        this.maximumCode = (uint)((1UL << bitsPerSample) - 1UL);
        this.colorOperator = new TiffGrayBitOperator(this.maximumCode);
    }

    /// <inheritdoc />
    public override void Decode(ReadOnlySpan<byte> data, Buffer2D<TPixel> pixels, int left, int top, int width, int height)
    {
        InlineArray16<Vector4> vectorBuffer = default;
        Span<Vector4> vectors = this.GetColorBuffer(this.configuration, width, vectorBuffer);
        InlineArray16<float> codeBuffer = default;
        Span<float> codes = codeBuffer;
        int rowByteCount = ((width * this.bitsPerSample) + 7) / 8;
        int rowOffset = 0;

        for (int y = top; y < top + height; y++)
        {
            // TIFF pads each row to a full byte. Start the next row after those padding bits.
            ReadOnlySpan<byte> row = data.Slice(rowOffset, rowByteCount);
            Span<TPixel> pixelRow = pixels.DangerousGetRowSpan(y).Slice(left, width);

            // The maximum codes 1, 15 and 255 divide 255 exactly. The L8 conversion therefore preserves every sample.
            if (this.bitsPerSample is 1 or 4 or 8)
            {
                this.DecodeByteRow(row, vectors, pixelRow);
            }
            else
            {
                // Other depths can cross byte boundaries. One bit reader keeps its position across all blocks of this row.
                BitReader bitReader = new(row);
                for (int x = 0; x < width; x += codes.Length)
                {
                    int count = Math.Min(codes.Length, width - x);
                    Span<Vector4> block = this.GetColorBlock(vectors, x, count);

                    for (int sampleIndex = 0; sampleIndex < count; sampleIndex++)
                    {
                        uint value = (uint)bitReader.ReadBits(this.bitsPerSample);
                        codes[sampleIndex] = this.whiteIsZero ? this.maximumCode - value : value;
                    }

                    // Sequential bit extraction is independent of the SIMD width. Normalize the initialized codes with
                    // the shared SIMD traversal. The scalar operator handles the remaining pixels.
                    TiffOperatedColorConverter<TiffGrayFloat32Source, TiffGrayBitOperator, TiffVector4Store, float, Vector4>.Convert(
                        MemoryMarshal.AsBytes(codes[..count]), [], [], [], block, new(!BitConverter.IsLittleEndian), this.colorOperator, default);

                    this.StoreColorVectors(this.configuration, block, pixelRow.Slice(x, count), PixelAlphaRepresentation.None);
                }
            }

            this.CompleteColorRow(this.configuration, vectors, pixelRow, PixelAlphaRepresentation.None);

            rowOffset += rowByteCount;
        }
    }

    /// <summary>
    /// Expands one-, four- or eight-bit samples to bytes. A block starts at a byte boundary.
    /// </summary>
    /// <param name="row">The packed samples, including any padding bits in the last byte.</param>
    /// <param name="vectors">The row for color profile conversion, when required.</param>
    /// <param name="destination">The pixels in the decoded row.</param>
    private void DecodeByteRow(ReadOnlySpan<byte> row, Span<Vector4> vectors, Span<TPixel> destination)
    {
        // Convert several registers per call. The final block contains only the requested pixels.
        InlineArray256<byte> storage = default;
        Span<byte> buffer = storage;
        byte invert = this.whiteIsZero ? byte.MaxValue : (byte)0;
        int scale = byte.MaxValue / (int)this.maximumCode;

        for (int x = 0; x < destination.Length; x += buffer.Length)
        {
            int count = Math.Min(buffer.Length, destination.Length - x);
            int i = 0;
            if (Vector128.IsHardwareAccelerated)
            {
                for (; i <= count - Vector128<byte>.Count; i += Vector128<byte>.Count)
                {
                    int offset = x + i;
                    Vector128<byte> samples;
                    if (this.bitsPerSample == 1)
                    {
                        // Each half of the register repeats one input byte. The masks select its bits from high to low.
                        // A match sets all eight bits of the output lane, so the result is either 0 or 255.
                        Vector128<byte> bytes = Vector128.Create(Vector64.Create(row[offset / 8]), Vector64.Create(row[(offset / 8) + 1]));
                        Vector128<byte> masks = Vector128.Create(128, 64, 32, 16, 8, 4, 2, 1, 128, 64, 32, 16, 8, 4, 2, 1);
                        samples = Vector128.Equals(bytes & masks, masks);
                    }
                    else if (this.bitsPerSample == 4)
                    {
                        // Each byte holds two samples, with the first in the high nibble. The mask removes bits
                        // from the adjacent byte after the word shift. Each repeated nibble gives 17 times the sample.
                        Vector128<byte> bytes = Vector128.CreateScalar(MemoryMarshal.Read<ulong>(row[(offset / 2)..])).AsByte();
                        Vector128<byte> high = Vector128.ShiftRightLogical(bytes.AsUInt16(), 4).AsByte();
                        Vector128<byte> nibbles = Vector128_.UnpackLow(high, bytes) & Vector128.Create((byte)15);
                        samples = nibbles | Vector128.ShiftLeft(nibbles.AsUInt16(), 4).AsByte();
                    }
                    else
                    {
                        samples = Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(row), (nuint)offset);
                    }

                    (samples ^ Vector128.Create(invert)).StoreUnsafe(ref buffer[i]);
                }
            }

            // Each full group of 16 pixels ends at a byte boundary. The last group can end inside a byte.
            // The sample count excludes the padding bits.
            BitReader reader = new(row[(((x + i) * this.bitsPerSample) / 8)..]);
            for (; i < count; i++)
            {
                buffer[i] = (byte)((reader.ReadBits(this.bitsPerSample) * scale) ^ invert);
            }

            ReadOnlySpan<L8> luminance = MemoryMarshal.Cast<byte, L8>(buffer[..count]);
            if (!this.TryStoreColorPixels(this.configuration, luminance, vectors, x))
            {
                PixelOperations<TPixel>.Instance.From(this.configuration, luminance, destination.Slice(x, count));
            }
        }
    }
}
