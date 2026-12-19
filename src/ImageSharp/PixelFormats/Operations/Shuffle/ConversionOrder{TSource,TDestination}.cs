// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Converters;
using SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Shuffle;

/// <summary>
/// Combines the source and destination orders once so a row needs only one shuffle.
/// </summary>
/// <typeparam name="TSource">The source pixel format.</typeparam>
/// <typeparam name="TDestination">The destination pixel format.</typeparam>
internal readonly struct ConversionOrder<TSource, TDestination> : IComponentOrder
    where TSource : unmanaged, IPixel<TSource>
    where TDestination : unmanaged, IPixel<TDestination>
{
    /// <summary>
    /// Initializes static members of the <see cref="ConversionOrder{TSource, TDestination}"/> struct.
    /// </summary>
    static ConversionOrder()
    {
        // Map each destination slot to an RGBA component. Then find the source slot for that component.
        // For example, ARGB to BGRA reads source slots 3, 2, 1 and 0.
        InlineArray4<byte> order = default;
        for (int i = 0; i < 4; i++)
        {
            int component = SimdUtils.Shuffle.GetSourceIndex(WriteOrder<TDestination>.Order, i);
            order[i] = (byte)SimdUtils.Shuffle.GetSourceIndex(ReadOrder<TSource>.Order, component);
        }

        Order = SimdUtils.Shuffle.MMShuffle(order[3], order[2], order[1], order[0]);
        ComponentBits = Unsafe.SizeOf<TSource>() * 8 / WriteOrder<TSource>.ComponentCount;
    }

    /// <inheritdoc/>
    public static byte Order { get; }

    /// <summary>
    /// Gets the width of each stored component for this pair of formats.
    /// </summary>
    private static int ComponentBits { get; }

    /// <summary>
    /// Changes only the order of one pixel with matching component widths and encoding.
    /// </summary>
    /// <param name="source">The stored pixel.</param>
    /// <returns>The same components in destination order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TDestination Shuffle(TSource source)
    {
        if (ComponentShuffle<ConversionOrder<TSource, TDestination>>.IsIdentity)
        {
            return Unsafe.BitCast<TSource, TDestination>(source);
        }

        // The families validate the component width once. A partial pixel occupies
        // the low slots of the register. Both formats omit the same slots.
        if (ComponentBits == 8)
        {
            uint bytes = (uint)PixelOperations.LoadPackedComponents(source);
            bytes = ComponentShuffle<ConversionOrder<TSource, TDestination>>.Invoke(bytes);
            return PixelOperations.StorePackedComponents<TDestination>(bytes);
        }

        if (ComponentBits == 16)
        {
            ulong words = PixelOperations.LoadPackedComponents(source);
            words = ComponentShuffle<ConversionOrder<TSource, TDestination>>.Invoke(words);
            return PixelOperations.StorePackedComponents<TDestination>(words);
        }

        Vector4 pixel = PixelOperations.Load32BitComponents(source, 0);
        pixel = PixelOperations.Apply<ComponentShuffle<ConversionOrder<TSource, TDestination>>>(pixel);
        return Unsafe.As<Vector4, TDestination>(ref pixel);
    }

    /// <summary>
    /// Applies one combined shuffle to a row without a numeric conversion.
    /// </summary>
    /// <param name="source">The stored pixels.</param>
    /// <param name="destination">The same components in destination order.</param>
    public static void Shuffle(ReadOnlySpan<TSource> source, Span<TDestination> destination)
    {
        if (ComponentShuffle<ConversionOrder<TSource, TDestination>>.IsIdentity)
        {
            MemoryMarshal.Cast<TSource, TDestination>(source).CopyTo(destination);
            return;
        }

        if (ComponentBits == 8)
        {
            // The only change of order for a byte pair is a reversal.
            if (Unsafe.SizeOf<TSource>() == 2)
            {
                BinaryPrimitives.ReverseEndianness(MemoryMarshal.Cast<TSource, ushort>(source), MemoryMarshal.Cast<TDestination, ushort>(destination));
            }
            else if (Unsafe.SizeOf<TSource>() == 3)
            {
                SimdUtils.Shuffle3<ComponentShuffle<ConversionOrder<TSource, TDestination>>>(MemoryMarshal.AsBytes(source), MemoryMarshal.AsBytes(destination));
            }
            else
            {
                SimdUtils.Shuffle4<ComponentShuffle<ConversionOrder<TSource, TDestination>>>(MemoryMarshal.AsBytes(source), MemoryMarshal.AsBytes(destination));
            }
        }
        else if (ComponentBits == 16)
        {
            ShuffleUInt16(source, destination);
        }
        else
        {
            PixelOperations.Convert32BitComponents<TSource, TDestination, ComponentShuffle<ConversionOrder<TSource, TDestination>>>(
                source,
                destination,
                0);
        }
    }

    /// <summary>
    /// Copies byte components in destination order. The byte family supplies the padding for missing components.
    /// </summary>
    /// <param name="source">The source pixels.</param>
    /// <param name="destination">One destination pixel for each source pixel.</param>
    public static void ShuffleByte(ReadOnlySpan<TSource> source, Span<TDestination> destination)
        => PixelOperations.Convert8BitComponents<TSource, TDestination, ComponentShuffle<ConversionOrder<TSource, TDestination>>>(
            source,
            destination,
            BytePixelOperations<TSource>.Padding);

    /// <summary>
    /// Copies 16-bit components in destination order. The reader pads missing components before the shuffle.
    /// </summary>
    /// <param name="source">The source pixels.</param>
    /// <param name="destination">One destination pixel for each source pixel.</param>
    public static void ShuffleUInt16(ReadOnlySpan<TSource> source, Span<TDestination> destination)
        => PixelConverter.UInt16Writer<TSource, PixelConverter.UInt16Reader<TSource, TSource, ushort>>
            .Store<ComponentShuffle<ConversionOrder<TSource, TDestination>>, TDestination>(source, destination);
}
