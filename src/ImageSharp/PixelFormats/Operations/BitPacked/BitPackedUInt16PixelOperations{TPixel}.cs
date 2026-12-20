// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats.Operations.Converters;
using SixLabors.ImageSharp.PixelFormats.Operations.Shuffle;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.BitPacked;

/// <summary>
/// Converts color and optional straight alpha fields in one unsigned 16-bit word.
/// Declare each field in order from the least significant bit. Each field can use one to ten bits.
/// </summary>
/// <typeparam name="TPixel">The stored pixel format.</typeparam>
public class BitPackedUInt16PixelOperations<TPixel> : BitPackedPixelOperations<TPixel, ushort>
    where TPixel : unmanaged, IPixel<TPixel>, IPackedPixel<ushort>
{
    /// <summary>
    /// Gets a value indicating whether each color uses five or six bits and alpha uses at most one bit.
    /// The masks for five and six bits are 31 and 63.
    /// </summary>
    internal override bool CanUsePacked16Kernels { get; } =
        PackedFields<TPixel>.RedMask is 31 or 63 &&
        PackedFields<TPixel>.GreenMask is 31 or 63 &&
        PackedFields<TPixel>.BlueMask is 31 or 63 &&
        PackedFields<TPixel>.AlphaMask <= 1;

    /// <inheritdoc/>
    internal override void CopyTo<TDestination>(ReadOnlySpan<TPixel> source, Span<TDestination> destination, UnsignedPixelOperations<TDestination> writer)
    {
        // Direct conversions scale each field independently. Only the general writer can apply alpha.
        if (!this.CanUsePacked16Kernels || PixelOperations<TDestination>.IsAssociated)
        {
            base.CopyTo(source, destination, writer);
            return;
        }

        if (writer.CanUsePacked16Kernels)
        {
            PixelConverter.Packed16Kernels<TPixel, TDestination>.ConvertPacked(source, destination);
            return;
        }

        if (writer.Encoding == ComponentEncoding.Unorm8 && WriteOrder<TDestination>.HasRgb)
        {
            PixelConverter.Packed16Kernels<TPixel, TDestination>.UnpackToBytes(source, destination);
            return;
        }

        base.CopyTo(source, destination, writer);
    }
}
