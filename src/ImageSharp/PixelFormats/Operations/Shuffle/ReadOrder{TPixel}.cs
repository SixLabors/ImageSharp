// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.PixelFormats.Operations.Shuffle;

/// <summary>
/// Selects stored components in working order. Luminance uses the first color slot.
/// </summary>
/// <typeparam name="TPixel">The stored pixel format.</typeparam>
internal readonly struct ReadOrder<TPixel> : IComponentOrder
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <summary>
    /// Initializes static members of the <see cref="ReadOrder{TPixel}"/> struct.
    /// </summary>
    static ReadOrder()
    {
        // Invert the storage order. ARGB writes slots 3, 0, 1, 2 and reads slots 1, 2, 3, 0.
        InlineArray4<byte> read = default;
        for (int i = 0; i < 4; i++)
        {
            int component = SimdUtils.Shuffle.GetSourceIndex(WriteOrder<TPixel>.Order, i);
            read[component] = (byte)i;
        }

        Order = SimdUtils.Shuffle.MMShuffle(read[3], read[2], read[1], read[0]);
        AlphaIndex = read[(int)PixelComponent.Alpha];
    }

    /// <inheritdoc/>
    public static byte Order { get; }

    /// <summary>
    /// Gets the slot that supplies alpha. If the pixel omits alpha, slot 3 supplies the opaque value.
    /// </summary>
    public static int AlphaIndex { get; }
}
