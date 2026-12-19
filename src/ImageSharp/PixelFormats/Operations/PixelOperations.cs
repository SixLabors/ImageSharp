// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.PixelFormats.Operations.Shuffle;

namespace SixLabors.ImageSharp.PixelFormats.Operations;

/// <summary>
/// Converts pixels and applies component operations to individual pixels and rows.
/// </summary>
/// <remarks>
/// The public methods check the buffers. The shared methods select a conversion for the two storage formats.
/// The pixel families define the component ranges, alpha rules and storage order.
/// </remarks>
internal static partial class PixelOperations
{
    /// <summary>
    /// Selects the alpha representation of the format unless the caller specifies one.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="representation">The requested range and alpha representation.</param>
    /// <returns>The representation with explicit alpha.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PixelVectorRepresentation ResolveRepresentation<TPixel>(PixelVectorRepresentation representation)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Guard.MustBeLessThanOrEqualTo((uint)representation, (uint)PixelVectorRepresentation.AssociatedNormalized, nameof(representation));
        if (representation is PixelVectorRepresentation.Native or PixelVectorRepresentation.Normalized)
        {
            bool associated = PixelOperations<TPixel>.IsAssociated;
            if (representation == PixelVectorRepresentation.Native)
            {
                return associated ? PixelVectorRepresentation.Associated : PixelVectorRepresentation.Unassociated;
            }

            return associated ? PixelVectorRepresentation.AssociatedNormalized : PixelVectorRepresentation.UnassociatedNormalized;
        }

        return representation;
    }

    /// <summary>
    /// Converts one stored pixel and preserves the RGB encoding.
    /// </summary>
    /// <typeparam name="TSource">The source pixel format.</typeparam>
    /// <typeparam name="TDestination">The destination pixel format.</typeparam>
    /// <param name="configuration">The caller's configuration.</param>
    /// <param name="source">The stored pixel.</param>
    /// <param name="reader">The source operations.</param>
    /// <param name="writer">The destination operations.</param>
    /// <returns>The converted pixel.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TDestination ConvertPixels<TSource, TDestination>(
        Configuration configuration,
        TSource source,
        PixelOperations<TSource> reader,
        PixelOperations<TDestination> writer)
        where TSource : unmanaged, IPixel<TSource>
        where TDestination : unmanaged, IPixel<TDestination>
    {
        if (TryConvertStored(source, reader, writer, out TDestination pixel))
        {
            return pixel;
        }

        PixelVectorRepresentation representation = GetConversionRepresentation<TSource, TDestination>();
        Vector4 value = reader.ToVector4Core(configuration, source, representation, false);

        // The same layout check lets a single pixel and a row keep the reader's vector.
        return CanStoreVector(reader, writer)
            ? Unsafe.BitCast<Vector4, TDestination>(value)
            : writer.FromVector4Core(configuration, value, representation, false);
    }

    /// <summary>
    /// Converts a pixel with a new opacity. A destination without alpha ignores the new opacity.
    /// </summary>
    /// <typeparam name="TSource">The source pixel format.</typeparam>
    /// <typeparam name="TDestination">The destination pixel format.</typeparam>
    /// <param name="configuration">The caller's configuration.</param>
    /// <param name="source">The original pixel.</param>
    /// <param name="alpha">The new opacity in the range from zero to one.</param>
    /// <returns>The converted pixel with the opacity that the destination can represent.</returns>
    public static TDestination ConvertWithAlpha<TSource, TDestination>(Configuration configuration, TSource source, float alpha)
        where TSource : unmanaged, IPixel<TSource>
        where TDestination : unmanaged, IPixel<TDestination>
    {
        PixelOperations<TSource> reader = PixelOperations<TSource>.Instance;
        PixelOperations<TDestination> writer = PixelOperations<TDestination>.Instance;
        PixelAlphaRepresentation representation = PixelOperations<TDestination>.PixelInfo.AlphaRepresentation;
        if (representation == PixelAlphaRepresentation.None)
        {
            return ConvertPixels(configuration, source, reader, writer);
        }

        if (representation == PixelAlphaRepresentation.Unassociated)
        {
            // A direct conversion can preserve more RGB bits than a normalized vector.
            if (TryConvertStored(source, reader, writer, out TDestination pixel))
            {
                return writer.WithAlpha(configuration, pixel, alpha);
            }
        }
        else
        {
            UnsignedPixelOperations<TSource>? input = reader.Unsigned;
            UnsignedPixelOperations<TDestination>? output = writer.Unsigned;
            if (input is not null && output is not null)
            {
                // Round associated RGB once, using the final alpha code.
                return output.ReplaceAlpha(input.Read(source), PixelOperations<TSource>.IsAssociated, alpha);
            }
        }

        // Set the new alpha before the writer packs the pixel or associates RGB.
        Vector4 value = reader.ToVector4Core(configuration, source, PixelVectorRepresentation.UnassociatedNormalized, false);
        value.W = alpha;
        return writer.FromVector4Core(configuration, value, PixelVectorRepresentation.UnassociatedNormalized, false);
    }

    /// <summary>
    /// Converts a row and preserves the RGB encoding. Formats without a direct conversion exchange normalized vectors.
    /// </summary>
    /// <typeparam name="TSource">The source pixel format.</typeparam>
    /// <typeparam name="TDestination">The destination pixel format.</typeparam>
    /// <param name="configuration">The caller's configuration.</param>
    /// <param name="source">The source pixels.</param>
    /// <param name="destination">The destination pixels.</param>
    /// <param name="reader">The operations that unpack the source.</param>
    /// <param name="writer">The operations that pack the destination.</param>
    public static void ConvertPixels<TSource, TDestination>(
        Configuration configuration,
        ReadOnlySpan<TSource> source,
        Span<TDestination> destination,
        PixelOperations<TSource> reader,
        PixelOperations<TDestination> writer)
        where TSource : unmanaged, IPixel<TSource>
        where TDestination : unmanaged, IPixel<TDestination>
    {
        if (Unsafe.SizeOf<TSource>() == Unsafe.SizeOf<TDestination>() && ReferenceEquals(reader, writer))
        {
            // Both operations use the same storage. CopyTo also handles overlapping spans.
            MemoryMarshal.Cast<TSource, TDestination>(source).CopyTo(destination);
            return;
        }

        if (source.IsEmpty)
        {
            return;
        }

        if (CanShuffle(reader, writer))
        {
            ConversionOrder<TSource, TDestination>.Shuffle(source, destination);
            return;
        }

        // Unsigned families exchange integer codes even for separate instances of the operations.
        // A float has only 24 bits of precision and can lose the low bits of a 32-bit code.
        UnsignedPixelOperations<TSource>? input = reader.Unsigned;
        UnsignedPixelOperations<TDestination>? output = writer.Unsigned;
        if (input is not null && output is not null)
        {
            // For equal component widths, copy the codes directly. The component counts can differ.
            // If the alpha representation changes between straight and associated, the family must also scale RGB.
            ComponentEncoding encoding = input.Encoding;
            if (encoding == output.Encoding && PixelOperations<TSource>.IsAssociated == PixelOperations<TDestination>.IsAssociated)
            {
                if (encoding == ComponentEncoding.Unorm8)
                {
                    ConversionOrder<TSource, TDestination>.ShuffleByte(source, destination);
                    return;
                }

                if (encoding == ComponentEncoding.Unorm16)
                {
                    ConversionOrder<TSource, TDestination>.ShuffleUInt16(source, destination);
                    return;
                }
            }

            input.CopyTo(source, destination, output);
            return;
        }

        PixelVectorRepresentation representation = GetConversionRepresentation<TSource, TDestination>();

        // Some readers use a byte span over the output. Its length must fit in an int.
        // For larger rows, the reader and writer exchange one block of vectors at a time.
        if (destination.Length <= int.MaxValue / Unsafe.SizeOf<Vector4>() && CanStoreVector(reader, writer))
        {
            reader.ToVector4Core(configuration, source, MemoryMarshal.Cast<TDestination, Vector4>(destination), representation, false);
            return;
        }

        ConvertViaVector4(configuration, source, destination, reader, writer, representation);
    }

    /// <summary>
    /// Applies the same operation to a single pixel and to the last pixel of a row.
    /// </summary>
    /// <typeparam name="TOperator">The operation or chain of operations.</typeparam>
    /// <param name="source">One RGBA pixel.</param>
    /// <returns>The converted pixel.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 Apply<TOperator>(Vector4 source)
        where TOperator : struct, IRgbaOperator
        => Vector128.IsHardwareAccelerated ? TOperator.Apply(source.AsVector128()).AsVector4() : TOperator.Apply(source);

    /// <summary>
    /// Applies <typeparamref name="TOperator"/> to each pixel while writing the destination.
    /// </summary>
    /// <typeparam name="TOperator">The operation or sequence of operations for each pixel.</typeparam>
    /// <param name="source">The source pixel vectors.</param>
    /// <param name="destination">Caller-owned storage with at least the source length.</param>
    public static void Apply<TOperator>(ReadOnlySpan<Vector4> source, Span<Vector4> destination)
        where TOperator : struct, IRgbaOperator
        => Convert32BitComponents<Vector4, Vector4, TOperator>(source, destination, 0);

    /// <summary>
    /// Applies one operation to each group of four slots. The storage types set the load and store widths.
    /// </summary>
    /// <typeparam name="TSource">The source pixel with one to four 32-bit components.</typeparam>
    /// <typeparam name="TDestination">The destination pixel with one to four 32-bit components.</typeparam>
    /// <typeparam name="TOperator">The shuffle or conversion to apply between load and store.</typeparam>
    /// <param name="source">The source pixels.</param>
    /// <param name="destination">One destination pixel for each source pixel.</param>
    /// <param name="padding">The bits for the last slot when the source has fewer than four components.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Convert32BitComponents<TSource, TDestination, TOperator>(
        ReadOnlySpan<TSource> source,
        Span<TDestination> destination,
        uint padding)
        where TSource : unmanaged
        where TDestination : unmanaged
        where TOperator : struct, IRgbaOperator
    {
        if (TOperator.IsIdentity && Unsafe.SizeOf<TSource>() == Unsafe.SizeOf<TDestination>())
        {
            MemoryMarshal.Cast<TSource, TDestination>(source).CopyTo(destination);
            return;
        }

        // For an in-place operation, each load must read the entire group before the store replaces it.
        ref TSource sourceBase = ref MemoryMarshal.GetReference(source);
        ref TDestination destinationBase = ref MemoryMarshal.GetReference(destination);
        int index = 0;

        // Each register holds complete pixels. A 512-bit register holds four pixels and a 256-bit register holds two.
        // The next loop starts at the first unread pixel. Unaligned loads allow the row to start at any byte.
        if (Vector512.IsHardwareAccelerated)
        {
            for (; index <= source.Length - 4; index += 4)
            {
                Load32BitComponents(ref Unsafe.Add(ref sourceBase, (uint)index), padding, out Vector512<float> value);
                Store32BitComponents(TOperator.Apply(value).AsUInt32(), ref Unsafe.Add(ref destinationBase, (uint)index));
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            for (; index <= source.Length - 2; index += 2)
            {
                Load32BitComponents(ref Unsafe.Add(ref sourceBase, (uint)index), padding, out Vector256<float> value);
                Store32BitComponents(TOperator.Apply(value).AsUInt32(), ref Unsafe.Add(ref destinationBase, (uint)index));
            }
        }

        // One 128-bit register holds one pixel. Without SIMD, Apply uses the scalar operation for every pixel.
        for (; index < source.Length; index++)
        {
            Vector4 value = Apply<TOperator>(Load32BitComponents(source[index], padding));
            destination[index] = Unsafe.As<Vector4, TDestination>(ref value);
        }
    }

    /// <summary>
    /// Converts a row in blocks when the formats need an intermediate vector.
    /// </summary>
    /// <typeparam name="TSource">The source pixel format.</typeparam>
    /// <typeparam name="TDestination">The destination pixel format.</typeparam>
    /// <param name="configuration">The caller's configuration.</param>
    /// <param name="source">The stored pixels.</param>
    /// <param name="destination">The destination row.</param>
    /// <param name="reader">The source operations.</param>
    /// <param name="writer">The destination operations.</param>
    /// <param name="representation">The normalized representation shared by both operations.</param>
    // Keep the 1 KiB buffer in this stack frame. Inlining can make direct conversions clear it on every call.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ConvertViaVector4<TSource, TDestination>(
        Configuration configuration,
        ReadOnlySpan<TSource> source,
        Span<TDestination> destination,
        PixelOperations<TSource> reader,
        PixelOperations<TDestination> writer,
        PixelVectorRepresentation representation)
        where TSource : unmanaged, IPixel<TSource>
        where TDestination : unmanaged, IPixel<TDestination>
    {
        InlineArray64<Vector4> buffer = default;
        Span<Vector4> vectors = buffer;
        while (!source.IsEmpty)
        {
            // The reader fills only this part of the buffer. The writer consumes it before the next block replaces it.
            int count = Math.Min(source.Length, vectors.Length);
            Span<Vector4> block = vectors[..count];
            reader.ToVector4Core(configuration, source[..count], block, representation, false);
            writer.FromVector4Core(configuration, block, destination[..count], representation, false);

            source = source[count..];
            destination = destination[count..];
        }
    }

    /// <summary>
    /// Converts one pixel directly when the formats can exchange stored components.
    /// </summary>
    /// <typeparam name="TSource">The source pixel format.</typeparam>
    /// <typeparam name="TDestination">The destination pixel format.</typeparam>
    /// <param name="source">The stored pixel.</param>
    /// <param name="reader">The source operations.</param>
    /// <param name="writer">The destination operations.</param>
    /// <param name="pixel">The converted pixel when the conversion succeeds.</param>
    /// <returns>False when the formats need a normalized vector.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryConvertStored<TSource, TDestination>(
        TSource source,
        PixelOperations<TSource> reader,
        PixelOperations<TDestination> writer,
        out TDestination pixel)
        where TSource : unmanaged, IPixel<TSource>
        where TDestination : unmanaged, IPixel<TDestination>
    {
        if (Unsafe.SizeOf<TSource>() == Unsafe.SizeOf<TDestination>() && ReferenceEquals(reader, writer))
        {
            pixel = Unsafe.BitCast<TSource, TDestination>(source);
            return true;
        }

        if (CanShuffle(reader, writer))
        {
            pixel = ConversionOrder<TSource, TDestination>.Shuffle(source);
            return true;
        }

        UnsignedPixelOperations<TSource>? input = reader.Unsigned;
        UnsignedPixelOperations<TDestination>? output = writer.Unsigned;
        if (input is not null && output is not null)
        {
            pixel = input.CopyTo(source, output);
            return true;
        }

        pixel = default;
        return false;
    }

    /// <summary>
    /// Selects the normalized representation that the reader and writer share.
    /// </summary>
    /// <typeparam name="TSource">The source pixel format.</typeparam>
    /// <typeparam name="TDestination">The destination pixel format.</typeparam>
    /// <returns>Associated RGB when both formats store it. Otherwise, straight RGB.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static PixelVectorRepresentation GetConversionRepresentation<TSource, TDestination>()
        where TSource : unmanaged, IPixel<TSource>
        where TDestination : unmanaged, IPixel<TDestination>
        => PixelOperations<TSource>.IsAssociated && PixelOperations<TDestination>.IsAssociated
            ? PixelVectorRepresentation.AssociatedNormalized
            : PixelVectorRepresentation.UnassociatedNormalized;

    /// <summary>
    /// Checks whether the operations can move the stored components without changing their values.
    /// </summary>
    /// <typeparam name="TSource">The source pixel format.</typeparam>
    /// <typeparam name="TDestination">The destination pixel format.</typeparam>
    /// <param name="reader">The source operations.</param>
    /// <param name="writer">The destination operations.</param>
    /// <returns>True when only the order can differ.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CanShuffle<TSource, TDestination>(PixelOperations<TSource> reader, PixelOperations<TDestination> writer)
        where TSource : unmanaged, IPixel<TSource>
        where TDestination : unmanaged, IPixel<TDestination>
    {
        // The families that support shuffling store components of equal width without padding.
        // For the same component set, equal pixel sizes therefore imply equal component widths.
        if (Unsafe.SizeOf<TSource>() != Unsafe.SizeOf<TDestination>())
        {
            return false;
        }

        if (!AreSharedOperations(reader, writer))
        {
            return false;
        }

        ComponentEncoding encoding = reader.Encoding;
        return encoding != ComponentEncoding.Other && encoding == writer.Encoding &&
            PixelOperations<TSource>.PixelInfo.AlphaRepresentation == PixelOperations<TDestination>.PixelInfo.AlphaRepresentation &&
            WriteOrder<TSource>.Components == WriteOrder<TDestination>.Components;
    }

    /// <summary>
    /// Checks whether a normalized vector from an unsigned reader is already in destination storage order.
    /// </summary>
    /// <remarks>
    /// An unsigned reader supplies bounded RGBA values. Four floats occupy the same 16 bytes as a Vector4.
    /// The direct store requires straight RGBA in that order. A separate writer can expect different units.
    /// </remarks>
    /// <typeparam name="TSource">The source pixel format.</typeparam>
    /// <typeparam name="TDestination">The destination pixel format.</typeparam>
    /// <param name="reader">The operations that unpack the source.</param>
    /// <param name="writer">The operations that pack the destination.</param>
    /// <returns>True when the reader supplies all four destination components.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CanStoreVector<TSource, TDestination>(PixelOperations<TSource> reader, PixelOperations<TDestination> writer)
        where TSource : unmanaged, IPixel<TSource>
        where TDestination : unmanaged, IPixel<TDestination>
        => Unsafe.SizeOf<TDestination>() == Unsafe.SizeOf<Vector4>()
            && reader.Unsigned is not null
            && writer.Encoding == ComponentEncoding.FloatingPoint
            && !PixelOperations<TDestination>.IsAssociated
            && ComponentShuffle<WriteOrder<TDestination>>.IsIdentity
            && AreSharedOperations(reader, writer);

    /// <summary>
    /// Checks whether both operations use the storage units specified by the pixel factories.
    /// An independent reader or writer can use different units for the same storage.
    /// </summary>
    /// <typeparam name="TSource">The source pixel format.</typeparam>
    /// <typeparam name="TDestination">The destination pixel format.</typeparam>
    /// <param name="reader">The source operations.</param>
    /// <param name="writer">The destination operations.</param>
    /// <returns>True if both operations are the shared instances.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool AreSharedOperations<TSource, TDestination>(PixelOperations<TSource> reader, PixelOperations<TDestination> writer)
        where TSource : unmanaged, IPixel<TSource>
        where TDestination : unmanaged, IPixel<TDestination>
        => ReferenceEquals(reader, PixelOperations<TSource>.Instance) && ReferenceEquals(writer, PixelOperations<TDestination>.Instance);
}
