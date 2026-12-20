// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Common.Helpers.Shuffle;
using SixLabors.ImageSharp.PixelFormats.Operations.Shuffle;

namespace SixLabors.ImageSharp.PixelFormats.Operations;

/// <content>
/// Loads and stores complete pixels in registers.
/// </content>
internal static partial class PixelOperations
{
    // These methods move storage bits. The pixel family supplies the numeric conversion and alpha rules.
    // A short pixel occupies the first slots of a four-component group in storage order.
    // For signed formats, a zero code can represent a nonzero color. The family restores missing values after conversion.

    /// <summary>
    /// Loads one to four bytes or words into the low bits of a register in storage order.
    /// </summary>
    /// <typeparam name="TPixel">A pixel with byte or 16-bit components.</typeparam>
    /// <param name="source">The stored components.</param>
    /// <returns>The stored bits with zero in the unused slots.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong LoadPackedComponents<TPixel>(TPixel source)
        where TPixel : unmanaged
    {
        // A decoder can supply words in separate registers. Loads of the same width let the CPU forward each stored word.
        // A triplet occupies exactly three or six bytes. A wider read can cross the end of the row.
        if (Unsafe.SizeOf<TPixel>() == 3)
        {
            InlineArray3<byte> bytes = Unsafe.BitCast<TPixel, InlineArray3<byte>>(source);
            return bytes[0] | ((uint)bytes[1] << 8) | ((uint)bytes[2] << 16);
        }

        if (Unsafe.SizeOf<TPixel>() == 6)
        {
            InlineArray3<ushort> words = Unsafe.BitCast<TPixel, InlineArray3<ushort>>(source);
            return words[0] | ((uint)words[1] << 16) | ((ulong)words[2] << 32);
        }

        if (Unsafe.SizeOf<TPixel>() == 8)
        {
            InlineArray4<ushort> words = Unsafe.BitCast<TPixel, InlineArray4<ushort>>(source);
            return words[0] | ((uint)words[1] << 16) | ((ulong)words[2] << 32) | ((ulong)words[3] << 48);
        }

        return Unsafe.SizeOf<TPixel>() switch
        {
            1 => Unsafe.BitCast<TPixel, byte>(source),
            2 => Unsafe.BitCast<TPixel, ushort>(source),
            _ => Unsafe.BitCast<TPixel, uint>(source),
        };
    }

    /// <summary>
    /// Stores the leading byte or word components after the destination shuffle.
    /// </summary>
    /// <typeparam name="TPixel">A pixel with one to four byte or word components.</typeparam>
    /// <param name="packed">The components in storage order, starting at the low bits.</param>
    /// <returns>The pixel without the padding slots.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TPixel StorePackedComponents<TPixel>(ulong packed)
        where TPixel : unmanaged
        => Unsafe.SizeOf<TPixel>() switch
        {
            1 => Unsafe.BitCast<byte, TPixel>((byte)packed),
            2 => Unsafe.BitCast<ushort, TPixel>((ushort)packed),
            4 => Unsafe.BitCast<uint, TPixel>((uint)packed),

            // Only triplets lack a matching integer type. Copy their three or six bytes.
            3 or 6 => Unsafe.As<ulong, TPixel>(ref packed),
            _ => Unsafe.BitCast<ulong, TPixel>(packed),
        };

    /// <summary>
    /// Reorders the stored bytes and supplies missing components before the shuffle.
    /// </summary>
    /// <typeparam name="TSource">The source pixel or four packed bytes.</typeparam>
    /// <typeparam name="TDestination">The destination pixel or four packed bytes.</typeparam>
    /// <typeparam name="TShuffle">The source indices in destination order.</typeparam>
    /// <param name="source">The input pixels.</param>
    /// <param name="destination">The output pixels.</param>
    /// <param name="padding">An opaque fourth byte if the source omits alpha. Otherwise, zero.</param>
    public static void Convert8BitComponents<TSource, TDestination, TShuffle>(
        ReadOnlySpan<TSource> source,
        Span<TDestination> destination,
        uint padding)
        where TSource : unmanaged
        where TDestination : unmanaged
        where TShuffle : struct, IComponentShuffle<byte, uint>
    {
        // Pad3Shuffle4 inserts opaque alpha. A triplet with stored alpha needs zero in its missing color slot.
        // The general path clears the unused slot before the shuffle places each component.
        if (Unsafe.SizeOf<TSource>() == 3 && Unsafe.SizeOf<TDestination>() == 4 && padding != 0)
        {
            SimdUtils.Pad3Shuffle4<TShuffle>(MemoryMarshal.AsBytes(source), MemoryMarshal.AsBytes(destination));
            return;
        }

        if (Unsafe.SizeOf<TSource>() == 4 && Unsafe.SizeOf<TDestination>() == 3)
        {
            SimdUtils.Shuffle4Slice3<TShuffle>(MemoryMarshal.AsBytes(source), MemoryMarshal.AsBytes(destination));
            return;
        }

        if (Unsafe.SizeOf<TSource>() == 4 && Unsafe.SizeOf<TDestination>() == 4)
        {
            SimdUtils.Shuffle4<TShuffle>(MemoryMarshal.AsBytes(source), MemoryMarshal.AsBytes(destination));
            return;
        }

        // Each lane holds one pixel. Load only the stored bytes and clear unused slots.
        // The shuffle places the requested components in the low bytes of each lane.
        int i = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            ref TSource first = ref MemoryMarshal.GetReference(source);
            Vector128<byte> fill = Vector128.Create(padding).AsByte();
            for (; i <= source.Length - 4; i += 4)
            {
                Vector128<byte> stored = Load8BitComponents(ref Unsafe.Add(ref first, (uint)i), 4);
                Store8BitComponents(TShuffle.Invoke(stored | fill), ref destination[i], 4);
            }
        }

        // Copy the same bytes for the remaining pixels and for scalar hardware.
        for (; i < source.Length; i++)
        {
            uint packed = (uint)LoadPackedComponents(source[i]) | padding;
            packed = TShuffle.Invoke(packed);
            destination[i] = StorePackedComponents<TDestination>(packed);
        }
    }

    /// <summary>
    /// Loads two or four byte pixels into four slots per pixel. Missing slots contain zero bits.
    /// </summary>
    /// <typeparam name="TPixel">One to four stored bytes or a packed group of four bytes.</typeparam>
    /// <param name="source">The first pixel to read.</param>
    /// <param name="count">The number of complete pixels in the group.</param>
    /// <returns>The expanded pixels in the low lanes of the register.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Load8BitComponents<TPixel>(ref TPixel source, int count)
        where TPixel : unmanaged
    {
        // The group size fixes the load width. Two RGB pixels, for example, occupy exactly six bytes.
        Vector128<byte> value = default;
        if (count == 4)
        {
            Unsafe.As<Vector128<byte>, InlineArray4<TPixel>>(ref value) = Unsafe.As<TPixel, InlineArray4<TPixel>>(ref source);
        }
        else
        {
            Unsafe.As<Vector128<byte>, InlineArray2<TPixel>>(ref value) = Unsafe.As<TPixel, InlineArray2<TPixel>>(ref source);
        }

        // Zero extension inserts empty slots after each single component or pair.
        return Unsafe.SizeOf<TPixel>() switch
        {
            1 => Vector128.WidenLower(Vector128.WidenLower(value)).AsByte(),
            2 => Vector128.WidenLower(value.AsUInt16()).AsByte(),
            3 => Vector128.ShuffleNative(value, SimdUtils.GetPad3Mask<byte>()),
            _ => value
        };
    }

    /// <summary>
    /// Stores the declared bytes of two or four pixels in storage order.
    /// </summary>
    /// <typeparam name="TPixel">One to four stored bytes or a packed group of four bytes.</typeparam>
    /// <param name="value">Four slots per pixel, with stored components first.</param>
    /// <param name="destination">The first pixel to write.</param>
    /// <param name="count">The number of complete pixels in the group.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Store8BitComponents<TPixel>(Vector128<byte> value, ref TPixel destination, int count)
        where TPixel : unmanaged
    {
        // Narrowing keeps the low bytes of each four-byte group. A triplet drops only the fourth byte.
        if (Unsafe.SizeOf<TPixel>() <= 2)
        {
            Vector128<ushort> pairs = Vector128.Narrow(value.AsUInt32(), Vector128<uint>.Zero);
            value = Unsafe.SizeOf<TPixel>() == 1 ? Vector128.Narrow(pairs, Vector128<ushort>.Zero) : pairs.AsByte();
        }
        else if (Unsafe.SizeOf<TPixel>() == 3)
        {
            value = Vector128.ShuffleNative(value, SimdUtils.GetSlice3Mask<byte>());
        }

        if (count == 4)
        {
            Unsafe.As<TPixel, InlineArray4<TPixel>>(ref destination) = Unsafe.As<Vector128<byte>, InlineArray4<TPixel>>(ref value);
        }
        else
        {
            Unsafe.As<TPixel, InlineArray2<TPixel>>(ref destination) = Unsafe.As<Vector128<byte>, InlineArray2<TPixel>>(ref value);
        }
    }

    /// <summary>
    /// Loads two pixels and inserts zero bits for components absent from their storage.
    /// </summary>
    /// <param name="source">The first stored component.</param>
    /// <param name="offset">The component offset of the first pixel.</param>
    /// <param name="componentCount">The number of stored components from one to four.</param>
    /// <param name="value">Two four-component groups in storage order.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Load16BitComponents(ref ushort source, nuint offset, int componentCount, out Vector128<ushort> value)
    {
        if (componentCount == 4)
        {
            value = Vector128.LoadUnsafe(ref source, offset);
            return;
        }

        ref byte start = ref Unsafe.As<ushort, byte>(ref Unsafe.Add(ref source, offset));

        if (componentCount == 3)
        {
            // Two triplets occupy exactly twelve bytes. Read eight bytes and then four
            // so the last pair in a row never reads past the end of the source.
            Vector128<uint> packed = Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(ref start)).AsUInt32();
            packed = packed.WithElement(2, Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref start, 8)));
            value = Vector128.ShuffleNative(packed.AsByte(), SimdUtils.GetPad3Mask<ushort>()).AsUInt16();
            return;
        }

        // A pair occupies one uint. Widening it to ulong appends two empty slots.
        // For a single component, insert an empty second slot first.
        Vector128<uint> pairs = componentCount == 2
            ? Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(ref start)).AsUInt32()
            : Vector128.WidenLower(Vector128.CreateScalar(Unsafe.ReadUnaligned<uint>(ref start)).AsUInt16());

        value = Vector128.WidenLower(pairs).AsUInt16();
    }

    /// <summary>
    /// Loads four pixels and inserts zero bits for components absent from their storage.
    /// </summary>
    /// <param name="source">The first stored component.</param>
    /// <param name="offset">The component offset of the first pixel.</param>
    /// <param name="componentCount">The number of stored components from one to four.</param>
    /// <param name="value">Four four-component groups in storage order.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Load16BitComponents(ref ushort source, nuint offset, int componentCount, out Vector256<ushort> value)
    {
        if (componentCount == 4)
        {
            value = Vector256.LoadUnsafe(ref source, offset);
            return;
        }

        if (componentCount == 3)
        {
            // Four pixels occupy twelve words. Load words 0 to 7 and 4 to 11 so both reads stay in the row.
            // The second pair starts four bytes into the upper lane. The high bit still clears each padding byte.
            Vector128<ushort> lower = Vector128.LoadUnsafe(ref source, offset);
            Vector128<ushort> upper = Vector128.LoadUnsafe(ref source, offset + 4);
            Vector128<byte> mask = SimdUtils.GetPad3Mask<ushort>();
            Vector256<byte> indices = Vector256.Create(mask, mask + Vector128.Create((byte)4));
            value = Vector256_.ShufflePerLane(Vector256.Create(lower, upper).AsByte(), indices).AsUInt16();
            return;
        }

        ref byte start = ref Unsafe.As<ushort, byte>(ref Unsafe.Add(ref source, offset));
        Vector128<uint> pairs = componentCount == 2
            ? Vector128.LoadUnsafe(ref source, offset).AsUInt32()
            : Vector128.WidenLower(Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(ref start)).AsUInt16());

        // WidenLower reads only the four pairs in the low half and appends two empty slots per pair.
        value = Vector256.WidenLower(pairs.ToVector256Unsafe()).AsUInt16();
    }

    /// <summary>
    /// Loads eight pixels and inserts zero bits for components absent from their storage.
    /// </summary>
    /// <param name="source">The first stored component.</param>
    /// <param name="offset">The component offset of the first pixel.</param>
    /// <param name="componentCount">The number of stored components from one to four.</param>
    /// <param name="value">Eight four-component groups in storage order.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Load16BitComponents(ref ushort source, nuint offset, int componentCount, out Vector512<ushort> value)
    {
        if (componentCount == 4)
        {
            value = Vector512.LoadUnsafe(ref source, offset);
            return;
        }

        if (componentCount == 3)
        {
            // Eight pixels occupy 24 words. Each half supplies twelve words from two overlapping loads.
            // The upper half starts at word 8, so skip its first four words. Index 32 inserts zero.
            Vector256<ushort> lower = Vector256.LoadUnsafe(ref source, offset);
            Vector256<ushort> upper = Vector256.LoadUnsafe(ref source, offset + 8);
            Vector512<ushort> indices = Vector512.Create(
                Vector256.Create((ushort)0, 1, 2, 32, 3, 4, 5, 32, 6, 7, 8, 32, 9, 10, 11, 32),
                Vector256.Create((ushort)20, 21, 22, 32, 23, 24, 25, 32, 26, 27, 28, 32, 29, 30, 31, 32));

            value = Vector512.Shuffle(Vector512.Create(lower, upper), indices);
            return;
        }

        Vector256<uint> pairs;
        if (componentCount == 2)
        {
            pairs = Vector256.LoadUnsafe(ref source, offset).AsUInt32();
        }
        else
        {
            Vector128<ushort> singles = Vector128.LoadUnsafe(ref source, offset);
            pairs = Vector256.Create(Vector128.WidenLower(singles), Vector128.WidenUpper(singles));
        }

        // WidenLower reads only the eight pairs in the low half and appends two empty slots per pair.
        value = Vector512.WidenLower(pairs.ToVector512Unsafe()).AsUInt16();
    }

    /// <summary>
    /// Stores two pixels, removing component slots that their format does not store.
    /// </summary>
    /// <param name="value">Two four-component groups after numeric packing.</param>
    /// <param name="destination">The first destination component.</param>
    /// <param name="offset">The component offset of the first pixel.</param>
    /// <param name="componentCount">The number of stored components from one to four.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Store16BitComponents(Vector128<ushort> value, ref ushort destination, nuint offset, int componentCount)
    {
        if (componentCount == 4)
        {
            value.StoreUnsafe(ref destination, offset);
            return;
        }

        if (componentCount == 3)
        {
            SimdUtils.Slice3(value, ref Unsafe.As<ushort, byte>(ref Unsafe.Add(ref destination, offset)));
            return;
        }

        // Unsigned narrowing discards the unused high words. It does not saturate or change stored component bits.
        Vector128<uint> pairs = Vector128.Narrow(value.AsUInt64(), Vector128<ulong>.Zero);
        ref byte start = ref Unsafe.As<ushort, byte>(ref Unsafe.Add(ref destination, offset));
        if (componentCount == 2)
        {
            Unsafe.WriteUnaligned(ref start, pairs.AsUInt64().ToScalar());
        }
        else
        {
            Vector128<ushort> singles = Vector128.Narrow(pairs, Vector128<uint>.Zero);
            Unsafe.WriteUnaligned(ref start, singles.AsUInt32().ToScalar());
        }
    }

    /// <summary>
    /// Stores four pixels, removing component slots that their format does not store.
    /// </summary>
    /// <param name="value">Four four-component groups after numeric packing.</param>
    /// <param name="destination">The first destination component.</param>
    /// <param name="offset">The component offset of the first pixel.</param>
    /// <param name="componentCount">The number of stored components from one to four.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Store16BitComponents(Vector256<ushort> value, ref ushort destination, nuint offset, int componentCount)
    {
        if (componentCount == 4)
        {
            value.StoreUnsafe(ref destination, offset);
            return;
        }

        if (componentCount == 3)
        {
            // Each half contains two pixels. Store their triplets in six consecutive words.
            Store16BitComponents(value.GetLower(), ref destination, offset, 3);
            Store16BitComponents(value.GetUpper(), ref destination, offset + 6, 3);
            return;
        }

        // Keep the low two words of each pixel. For one component, keep the low word of each pair.
        Vector128<uint> pairs = Vector128.Narrow(value.GetLower().AsUInt64(), value.GetUpper().AsUInt64());
        if (componentCount == 2)
        {
            pairs.AsUInt16().StoreUnsafe(ref destination, offset);
        }
        else
        {
            Vector128<ushort> singles = Vector128.Narrow(pairs, Vector128<uint>.Zero);
            Unsafe.WriteUnaligned(ref Unsafe.As<ushort, byte>(ref Unsafe.Add(ref destination, offset)), singles.AsUInt64().ToScalar());
        }
    }

    /// <summary>
    /// Stores eight pixels, removing component slots that their format does not store.
    /// </summary>
    /// <param name="value">Eight four-component groups after numeric packing.</param>
    /// <param name="destination">The first destination component.</param>
    /// <param name="offset">The component offset of the first pixel.</param>
    /// <param name="componentCount">The number of stored components from one to four.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Store16BitComponents(Vector512<ushort> value, ref ushort destination, nuint offset, int componentCount)
    {
        if (componentCount == 4)
        {
            value.StoreUnsafe(ref destination, offset);
            return;
        }

        if (componentCount == 3)
        {
            // Each half contains four complete pixels. The compacted lower half occupies twelve words.
            Store16BitComponents(value.GetLower(), ref destination, offset, 3);
            Store16BitComponents(value.GetUpper(), ref destination, offset + 12, 3);
            return;
        }

        // Each half supplies four pixels in source order. A single-component format also discards the second word of each pair.
        Vector256<uint> pairs = Vector256.Narrow(value.GetLower().AsUInt64(), value.GetUpper().AsUInt64());
        if (componentCount == 2)
        {
            pairs.AsUInt16().StoreUnsafe(ref destination, offset);
        }
        else
        {
            Vector128.Narrow(pairs.GetLower(), pairs.GetUpper()).StoreUnsafe(ref destination, offset);
        }
    }

    /// <summary>
    /// Loads one pixel into the first slots in storage order. The caller supplies the bits for an unused fourth slot.
    /// </summary>
    /// <typeparam name="TPixel">The stored pixel with one to four 32-bit components.</typeparam>
    /// <param name="source">The pixel in storage order.</param>
    /// <param name="padding">The bits for the last slot before the load.</param>
    /// <returns>The stored bits in the low slots, followed by the unused slots.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 Load32BitComponents<TPixel>(TPixel source, uint padding)
        where TPixel : unmanaged
    {
        // A full pixel replaces all four slots, including the padding. A shorter copy leaves the unused slots intact.
        // The bit copy preserves integer codes and IEEE payloads.
        Vector4 value = new(0F, 0F, 0F, BitConverter.UInt32BitsToSingle(padding));
        Unsafe.As<Vector4, TPixel>(ref value) = source;
        return value;
    }

    /// <summary>
    /// Loads two complete pixels. Each 128-bit lane contains one pixel in storage order.
    /// </summary>
    /// <typeparam name="TPixel">The stored pixel with one to four 32-bit components.</typeparam>
    /// <param name="source">The first pixel.</param>
    /// <param name="padding">The bits for the last slot before each load.</param>
    /// <param name="value">The two pixels with four slots each.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Load32BitComponents<TPixel>(ref TPixel source, uint padding, out Vector256<float> value)
        where TPixel : unmanaged
    {
        if (Unsafe.SizeOf<TPixel>() == Unsafe.SizeOf<Vector4>())
        {
            value = Unsafe.As<TPixel, Vector256<float>>(ref source);
            return;
        }

        // Read only the stored components, even when the pair ends at the row boundary.
        value = Vector256.Create(
            Load32BitComponents(source, padding).AsVector128(),
            Load32BitComponents(Unsafe.Add(ref source, 1), padding).AsVector128());
    }

    /// <summary>
    /// Loads four complete pixels. Each 128-bit lane contains one pixel in storage order.
    /// </summary>
    /// <typeparam name="TPixel">The stored pixel with one to four 32-bit components.</typeparam>
    /// <param name="source">The first pixel.</param>
    /// <param name="padding">The bits for the last slot before each load.</param>
    /// <param name="value">The four pixels with four slots each.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Load32BitComponents<TPixel>(ref TPixel source, uint padding, out Vector512<float> value)
        where TPixel : unmanaged
    {
        if (Unsafe.SizeOf<TPixel>() == Unsafe.SizeOf<Vector4>())
        {
            value = Unsafe.As<TPixel, Vector512<float>>(ref source);
            return;
        }

        Load32BitComponents(ref source, padding, out Vector256<float> lower);
        Load32BitComponents(ref Unsafe.Add(ref source, 2), padding, out Vector256<float> upper);
        value = Vector512.Create(lower, upper);
    }

    /// <summary>
    /// Stores two pixels after the operator puts the stored components first in each 128-bit lane.
    /// </summary>
    /// <typeparam name="TPixel">The destination pixel with one to four 32-bit components.</typeparam>
    /// <param name="value">The pixels in storage order.</param>
    /// <param name="destination">The first pixel to write.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Store32BitComponents<TPixel>(Vector256<uint> value, ref TPixel destination)
        where TPixel : unmanaged
    {
        // Keep the first one, two or three slots from each group of four. The typed store
        // writes exactly the compact group. A full pixel needs no shuffle.
        value = (Unsafe.SizeOf<TPixel>() / sizeof(uint)) switch
        {
            1 => Vector256.ShuffleNative(value, Vector256.Create(0U, 4U, 0U, 0U, 0U, 0U, 0U, 0U)),
            2 => Vector256.ShuffleNative(value, Vector256.Create(0U, 1U, 4U, 5U, 0U, 0U, 0U, 0U)),
            3 => Vector256.ShuffleNative(value, Vector256.Create(0U, 1U, 2U, 4U, 5U, 6U, 0U, 0U)),
            _ => value
        };

        Unsafe.As<TPixel, InlineArray2<TPixel>>(ref destination) = Unsafe.As<Vector256<uint>, InlineArray2<TPixel>>(ref value);
    }

    /// <summary>
    /// Stores four pixels after the operator puts the stored components first in each 128-bit lane.
    /// </summary>
    /// <typeparam name="TPixel">The destination pixel with one to four 32-bit components.</typeparam>
    /// <param name="value">The pixels in storage order.</param>
    /// <param name="destination">The first pixel to write.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Store32BitComponents<TPixel>(Vector512<uint> value, ref TPixel destination)
        where TPixel : unmanaged
    {
        // Keep the first one, two or three slots from each group of four. The typed store
        // writes exactly the compact group. A full pixel needs no shuffle.
        value = (Unsafe.SizeOf<TPixel>() / sizeof(uint)) switch
        {
            1 => Vector512.ShuffleNative(value, Vector512.Create(0U, 4U, 8U, 12U, 0U, 0U, 0U, 0U, 0U, 0U, 0U, 0U, 0U, 0U, 0U, 0U)),
            2 => Vector512.ShuffleNative(value, Vector512.Create(0U, 1U, 4U, 5U, 8U, 9U, 12U, 13U, 0U, 0U, 0U, 0U, 0U, 0U, 0U, 0U)),
            3 => Vector512.ShuffleNative(value, Vector512.Create(0U, 1U, 2U, 4U, 5U, 6U, 8U, 9U, 10U, 12U, 13U, 14U, 0U, 0U, 0U, 0U)),
            _ => value
        };

        Unsafe.As<TPixel, InlineArray4<TPixel>>(ref destination) = Unsafe.As<Vector512<uint>, InlineArray4<TPixel>>(ref value);
    }

    /// <summary>
    /// Replaces one straight alpha code without decoding RGB. Signed codes can have two
    /// representations of minus one. IEEE values can carry a NaN payload.
    /// </summary>
    /// <typeparam name="TPixel">The format that declares the position of alpha.</typeparam>
    /// <typeparam name="TComponent">The storage type of one component.</typeparam>
    /// <param name="source">The original pixel.</param>
    /// <param name="alpha">The new alpha in storage units.</param>
    /// <returns>The pixel with its original color bits.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TPixel ReplaceStoredAlpha<TPixel, TComponent>(TPixel source, TComponent alpha)
        where TPixel : unmanaged, IPixel<TPixel>
        where TComponent : unmanaged
    {
        // A missing alpha maps to a padding slot. Only write to a stored component.
        if (ReadOrder<TPixel>.AlphaIndex < WriteOrder<TPixel>.ComponentCount)
        {
            ref TComponent first = ref Unsafe.As<TPixel, TComponent>(ref source);
            Unsafe.Add(ref first, ReadOrder<TPixel>.AlphaIndex) = alpha;
        }

        return source;
    }

    /// <summary>
    /// Restores missing components after the signed conversion. A stored zero can map to a nonzero value.
    /// </summary>
    /// <typeparam name="TPixel">The format that declares the stored components.</typeparam>
    /// <param name="value">The decoded components in RGBA order.</param>
    /// <returns>Zero for each missing color and one for missing alpha.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 RestoreImplicitComponents<TPixel>(Vector4 value)
        where TPixel : unmanaged, IPixel<TPixel>
        => WriteOrder<TPixel>.ComponentCount == 4
            ? value
            : Vector4.ConditionalSelect(WriteOrder<TPixel>.Mask, value, Vector4.UnitW);

    /// <inheritdoc cref="RestoreImplicitComponents{TPixel}(Vector4)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> RestoreImplicitComponents<TPixel>(Vector256<float> value)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (WriteOrder<TPixel>.ComponentCount == 4)
        {
            return value;
        }

        // Repeat the same selection in each group of four lanes. Preserve the stored bits.
        Vector128<float> stored = WriteOrder<TPixel>.Mask.AsVector128();
        Vector128<float> missing = Vector4.UnitW.AsVector128();
        return Vector256.ConditionalSelect(Vector256.Create(stored, stored), value, Vector256.Create(missing, missing));
    }

    /// <inheritdoc cref="RestoreImplicitComponents{TPixel}(Vector4)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> RestoreImplicitComponents<TPixel>(Vector512<float> value)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (WriteOrder<TPixel>.ComponentCount == 4)
        {
            return value;
        }

        Vector128<float> stored = WriteOrder<TPixel>.Mask.AsVector128();
        Vector128<float> missing = Vector4.UnitW.AsVector128();
        Vector256<float> mask = Vector256.Create(stored, stored);
        Vector256<float> defaults = Vector256.Create(missing, missing);
        return Vector512.ConditionalSelect(Vector512.Create(mask, mask), value, Vector512.Create(defaults, defaults));
    }
}
