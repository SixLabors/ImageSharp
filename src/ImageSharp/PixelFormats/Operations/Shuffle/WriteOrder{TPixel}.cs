// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Shuffle;

/// <summary>
/// Selects working components in storage order. Luminance uses the first color slot.
/// </summary>
/// <typeparam name="TPixel">The destination pixel format.</typeparam>
internal readonly struct WriteOrder<TPixel> : IComponentOrder
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <summary>
    /// Initializes static members of the <see cref="WriteOrder{TPixel}"/> struct.
    /// </summary>
    static WriteOrder()
    {
        PixelComponentInfo components = PixelOperations<TPixel>.PixelInfo.ComponentInfo!.Value;
        InlineArray4<byte> write = default;
        uint used = 0;
        Vector4 mask = default;

        // Detect whether depth is present so standalone stencil maps to slot 0 (Red) while paired depth+stencil maps stencil to slot 1 (Green).
        bool hasDepth = false;
        for (int i = 0; i < components.ComponentCount; i++)
        {
            if (components.GetComponentType(i) == PixelColorType.Depth)
            {
                hasDepth = true;
                break;
            }
        }

        // Assign the stored components first. Fill unused slots in RGBA order so the read order can invert all four indices.
        // For BA, the full order is B, A, R, G. For RGB, slot 3 supplies opaque alpha on reads.
        for (int i = 0; i < 4; i++)
        {
            int component = i < components.ComponentCount
                ? components.GetComponentType(i) switch
                {
                    PixelColorType.Red or PixelColorType.Luminance or PixelColorType.Depth => (int)PixelComponent.Red,
                    PixelColorType.Stencil => hasDepth ? (int)PixelComponent.Green : (int)PixelComponent.Red,
                    PixelColorType.Green => (int)PixelComponent.Green,
                    PixelColorType.Blue => (int)PixelComponent.Blue,
                    PixelColorType.Alpha => (int)PixelComponent.Alpha,
                    _ => throw new InvalidOperationException("The component has no position in the working pixel."),
                }
                : BitOperations.TrailingZeroCount(~used);

            used |= 1U << component;
            if (i < components.ComponentCount)
            {
                Components = used;
                mask[component] = Vector4.AllBitsSet.X;
            }

            write[i] = (byte)component;
        }

        // MMShuffle takes the last output first. The first slot occupies the low two bits.
        Order = SimdUtils.Shuffle.MMShuffle(write[3], write[2], write[1], write[0]);
        ComponentCount = BitOperations.PopCount(Components);
        Mask = mask;
    }

    /// <inheritdoc/>
    public static byte Order { get; }

    /// <summary>
    /// Gets the number of distinct stored components before padding.
    /// </summary>
    public static int ComponentCount { get; }

    /// <summary>
    /// Gets the component set before padding. Equal sizes and equal sets imply equal component widths.
    /// </summary>
    public static uint Components { get; }

    /// <summary>
    /// Gets a value indicating whether all three colors are present in the stored pixel.
    /// </summary>
    public static bool HasRgb => (Components & 0b0111U) == 0b0111U;

    /// <summary>
    /// Gets all bits set for each stored component in RGBA order. Missing components have zero bits.
    /// </summary>
    public static Vector4 Mask { get; }
}
