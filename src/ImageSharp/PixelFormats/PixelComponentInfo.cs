// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Describes the order and precision of the components in a pixel.
/// </summary>
public readonly struct PixelComponentInfo
{
    private readonly Vector128<byte> precision;
    private readonly Vector128<byte> types;

    /// <summary>
    /// Initializes a new instance of the <see cref="PixelComponentInfo"/> struct.
    /// </summary>
    /// <param name="count">The number of stored components.</param>
    /// <param name="padding">The number of unused bits in the pixel.</param>
    /// <param name="precision">The bit depths in storage order.</param>
    /// <param name="types">The component type codes in storage order.</param>
    private PixelComponentInfo(int count, int padding, InlineArray16<byte> precision, InlineArray16<byte> types)
    {
        this.ComponentCount = count;
        this.Padding = padding;

        // Each lane describes one component. Unused lanes are zero so value equality
        // includes the complete layout, even when all components have the same precision.
        this.precision = Vector128.LoadUnsafe(ref precision[0]);
        this.types = Vector128.LoadUnsafe(ref types[0]);
    }

    /// <summary>
    /// Gets the number of components within the pixel.
    /// </summary>
    public int ComponentCount { get; }

    /// <summary>
    /// Gets the number of padding bits within the pixel.
    /// </summary>
    public int Padding { get; }

    /// <summary>
    /// Describes the components of a pixel in storage order, starting with the lowest address or least significant bits.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="components">The components in storage order. Specify one color flag and one bit depth per component.</param>
    /// <returns>The pixel component information.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The layout has more than 16 components or the sum of the bit depths exceeds the pixel size.
    /// A component has an invalid flag or a bit depth outside the range from 0 to 255.
    /// </exception>
    public static PixelComponentInfo Create<TPixel>(params ReadOnlySpan<(PixelColorType Type, int Precision)> components)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Guard.MustBeLessThanOrEqualTo(components.Length, 16, nameof(components));

        InlineArray16<byte> types = default;
        InlineArray16<byte> precision = default;
        int sum = 0;
        for (int i = 0; i < components.Length; i++)
        {
            // A component has one flag. Store its bit position plus one so zero
            // can identify a component whose type is unknown in encoded metadata.
            uint flag = (uint)components[i].Type;
            if (!BitOperations.IsPow2(flag))
            {
                throw new ArgumentOutOfRangeException(nameof(components), "Each component must have one color flag.");
            }

            types[i] = (byte)(BitOperations.TrailingZeroCount(flag) + 1);
            int bits = components[i].Precision;
            Guard.MustBeLessThanOrEqualTo((uint)bits, byte.MaxValue, nameof(components));
            precision[i] = (byte)bits;
            sum += bits;
        }

        // The size of the struct includes padding. Only the bits that belong to components
        // contribute to the sum. The difference gives the number of unused bits per pixel.
        int bitsPerPixel = Unsafe.SizeOf<TPixel>() * 8;
        Guard.MustBeLessThanOrEqualTo(sum, bitsPerPixel, nameof(components));
        return new PixelComponentInfo(components.Length, bitsPerPixel - sum, precision, types);
    }

    /// <summary>
    /// Describes encoded components when only their precision is known.
    /// </summary>
    /// <param name="count">The number of components.</param>
    /// <param name="bitsPerPixel">The number of bits per pixel.</param>
    /// <param name="precision">The precision in bits of each component.</param>
    /// <returns>The pixel component information.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The count differs from the number of bit depths or exceeds 16.
    /// A bit depth is outside the range from 0 to 255 or the total exceeds the pixel size.
    /// </exception>
    public static PixelComponentInfo Create(int count, int bitsPerPixel, params ReadOnlySpan<int> precision)
    {
        if (count != precision.Length || precision.Length > 16)
        {
            throw new ArgumentOutOfRangeException(nameof(count), $"Count {count} must match the number of precision values and cannot exceed 16.");
        }

        InlineArray16<byte> bits = default;
        int sum = 0;
        for (int i = 0; i < precision.Length; i++)
        {
            int value = precision[i];
            Guard.MustBeLessThanOrEqualTo((uint)value, byte.MaxValue, nameof(precision));
            bits[i] = (byte)value;
            sum += value;
        }

        Guard.MustBeLessThanOrEqualTo(sum, bitsPerPixel, nameof(precision));

        // The file gives the bit depths without the component order. Leave the type codes
        // at zero so GetComponentType returns None for each component.
        return new PixelComponentInfo(count, bitsPerPixel - sum, bits, default);
    }

    /// <summary>
    /// Gets the type of a component in storage order.
    /// </summary>
    /// <param name="componentIndex">The zero-based component index.</param>
    /// <returns>The component flag, or <see cref="PixelColorType.None"/> if only precision is known.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The index is outside the pixel.</exception>
    public PixelColorType GetComponentType(int componentIndex)
    {
        Guard.MustBeLessThan((uint)componentIndex, (uint)this.ComponentCount, nameof(componentIndex));
        int type = this.types[componentIndex];
        return type == 0 ? PixelColorType.None : (PixelColorType)(1 << (type - 1));
    }

    /// <summary>
    /// Gets the precision of a component in storage order.
    /// </summary>
    /// <param name="componentIndex">The zero-based component index.</param>
    /// <returns>The number of bits in the component.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The index is outside the pixel.</exception>
    public int GetComponentPrecision(int componentIndex)
    {
        Guard.MustBeLessThan((uint)componentIndex, (uint)this.ComponentCount, nameof(componentIndex));
        return this.precision[componentIndex];
    }

    /// <summary>
    /// Returns the maximum precision in bits of all components.
    /// </summary>
    /// <returns>The largest component precision, or zero if the pixel has no components.</returns>
    public int GetMaximumComponentPrecision()
    {
        int maxPrecision = 0;
        for (int i = 0; i < this.ComponentCount; i++)
        {
            maxPrecision = Math.Max(maxPrecision, this.precision[i]);
        }

        return maxPrecision;
    }
}
