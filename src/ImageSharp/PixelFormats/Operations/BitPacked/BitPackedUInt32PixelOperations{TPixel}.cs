// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.PixelFormats.Operations.BitPacked;

/// <summary>
/// Converts color and optional straight alpha fields in one unsigned 32-bit word.
/// Declare each field in order from the least significant bit. Each field can use one to ten bits.
/// </summary>
/// <typeparam name="TPixel">The stored pixel format.</typeparam>
public class BitPackedUInt32PixelOperations<TPixel> : BitPackedPixelOperations<TPixel, uint>
    where TPixel : unmanaged, IPixel<TPixel>, IPackedPixel<uint>
{
}
