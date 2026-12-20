// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Converters;

/// <content>
/// Changes the precision of unsigned components before the source operations arrange them in registers.
/// </content>
internal static partial class PixelConverter
{
    /// <summary>
    /// Scales 8-bit samples to 16-bit samples, as <see cref="ColorNumerics.From8BitTo16Bit(byte)"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A byte expands to a word by multiplication by 257. This repeats the byte in both halves of the word.
    /// Each load supplies two registers of words. The lower half of the input supplies the first register.
    /// </para>
    /// <para>
    /// The source can occupy the last half of the destination buffer. Each iteration reads the entire group before the first store.
    /// After the first k samples, the output occupies 2k bytes. The next input starts at byte <c>source.Length + k</c>.
    /// </para>
    /// </remarks>
    /// <param name="source">The 8-bit samples.</param>
    /// <param name="destination">The 16-bit samples. The caller checks the length.</param>
    public static void ScaleUnorm8To16(ReadOnlySpan<byte> source, Span<ushort> destination)
    {
        ref byte sourceBase = ref MemoryMarshal.GetReference(source);
        ref ushort destinationBase = ref MemoryMarshal.GetReference(destination);
        nuint length = (uint)source.Length;
        nuint x = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            for (; x + (uint)Vector512<byte>.Count <= length; x += (uint)Vector512<byte>.Count)
            {
                Vector512<byte> samples = Vector512.LoadUnsafe(ref sourceBase, x);
                Vector512<ushort> lower = Vector512.WidenLower(samples);
                Vector512<ushort> upper = Vector512.WidenUpper(samples);
                (Vector512.ShiftLeft(lower, 8) | lower).StoreUnsafe(ref destinationBase, x);
                (Vector512.ShiftLeft(upper, 8) | upper).StoreUnsafe(ref destinationBase, x + (uint)Vector512<ushort>.Count);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            for (; x + (uint)Vector256<byte>.Count <= length; x += (uint)Vector256<byte>.Count)
            {
                Vector256<byte> samples = Vector256.LoadUnsafe(ref sourceBase, x);
                Vector256<ushort> lower = Vector256.WidenLower(samples);
                Vector256<ushort> upper = Vector256.WidenUpper(samples);
                (Vector256.ShiftLeft(lower, 8) | lower).StoreUnsafe(ref destinationBase, x);
                (Vector256.ShiftLeft(upper, 8) | upper).StoreUnsafe(ref destinationBase, x + (uint)Vector256<ushort>.Count);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; x + (uint)Vector128<byte>.Count <= length; x += (uint)Vector128<byte>.Count)
            {
                Vector128<byte> samples = Vector128.LoadUnsafe(ref sourceBase, x);
                Vector128<ushort> lower = Vector128.WidenLower(samples);
                Vector128<ushort> upper = Vector128.WidenUpper(samples);
                (Vector128.ShiftLeft(lower, 8) | lower).StoreUnsafe(ref destinationBase, x);
                (Vector128.ShiftLeft(upper, 8) | upper).StoreUnsafe(ref destinationBase, x + (uint)Vector128<ushort>.Count);
            }
        }

        for (; x < length; x++)
        {
            Unsafe.Add(ref destinationBase, x) = ColorNumerics.From8BitTo16Bit(Unsafe.Add(ref sourceBase, x));
        }
    }

    /// <summary>
    /// Reads one register of unsigned components at the destination precision.
    /// </summary>
    /// <typeparam name="TInput">The stored byte or word.</typeparam>
    /// <typeparam name="TOutput">The requested byte or word.</typeparam>
    /// <param name="source">The first stored component.</param>
    /// <param name="offset">The component index.</param>
    /// <param name="value">The converted components in source order.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void LoadComponents<TInput, TOutput>(ref TInput source, nuint offset, out Vector512<TOutput> value)
        where TInput : unmanaged
        where TOutput : unmanaged
    {
        if (Unsafe.SizeOf<TInput>() == Unsafe.SizeOf<TOutput>())
        {
            value = Vector512.LoadUnsafe(ref source, offset).As<TInput, TOutput>();
            return;
        }

        if (Unsafe.SizeOf<TInput>() == sizeof(byte))
        {
            // One byte expands to two identical bytes. Load half a register to fill the output.
            Vector256<byte> bytes = Vector256.LoadUnsafe(ref Unsafe.As<TInput, byte>(ref source), offset);
            Vector512<ushort> words = Vector512.WidenLower(bytes.ToVector512());
            value = ((words << 8) | words).As<ushort, TOutput>();
            return;
        }

        // Round both groups of words before narrowing. Each group fills half the result.
        ref ushort first = ref Unsafe.As<TInput, ushort>(ref source);
        Vector512<ushort> lower = Vector512.LoadUnsafe(ref first, offset);
        Vector512<ushort> upper = Vector512.LoadUnsafe(ref first, offset + (uint)Vector512<ushort>.Count);
        value = Vector512.Narrow(ScaleUnorm16(lower), ScaleUnorm16(upper)).As<byte, TOutput>();
    }

    /// <summary>
    /// Reads one register of unsigned components at the destination precision.
    /// </summary>
    /// <typeparam name="TInput">The stored byte or word.</typeparam>
    /// <typeparam name="TOutput">The requested byte or word.</typeparam>
    /// <param name="source">The first stored component.</param>
    /// <param name="offset">The component index.</param>
    /// <param name="value">The converted components in source order.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void LoadComponents<TInput, TOutput>(ref TInput source, nuint offset, out Vector256<TOutput> value)
        where TInput : unmanaged
        where TOutput : unmanaged
    {
        if (Unsafe.SizeOf<TInput>() == Unsafe.SizeOf<TOutput>())
        {
            value = Vector256.LoadUnsafe(ref source, offset).As<TInput, TOutput>();
            return;
        }

        if (Unsafe.SizeOf<TInput>() == sizeof(byte))
        {
            // One byte expands to two identical bytes. Load half a register to fill the output.
            Vector128<byte> bytes = Vector128.LoadUnsafe(ref Unsafe.As<TInput, byte>(ref source), offset);
            Vector256<ushort> words = Vector256.WidenLower(bytes.ToVector256());
            value = ((words << 8) | words).As<ushort, TOutput>();
            return;
        }

        // Round both groups of words before narrowing. Each group fills half the result.
        ref ushort first = ref Unsafe.As<TInput, ushort>(ref source);
        Vector256<ushort> lower = Vector256.LoadUnsafe(ref first, offset);
        Vector256<ushort> upper = Vector256.LoadUnsafe(ref first, offset + (uint)Vector256<ushort>.Count);
        value = Vector256.Narrow(ScaleUnorm16(lower), ScaleUnorm16(upper)).As<byte, TOutput>();
    }

    /// <summary>
    /// Reads one register of unsigned components at the destination precision.
    /// </summary>
    /// <typeparam name="TInput">The stored byte or word.</typeparam>
    /// <typeparam name="TOutput">The requested byte or word.</typeparam>
    /// <param name="source">The first stored component.</param>
    /// <param name="offset">The component index.</param>
    /// <param name="value">The converted components in source order.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void LoadComponents<TInput, TOutput>(ref TInput source, nuint offset, out Vector128<TOutput> value)
        where TInput : unmanaged
        where TOutput : unmanaged
    {
        if (Unsafe.SizeOf<TInput>() == Unsafe.SizeOf<TOutput>())
        {
            value = Vector128.LoadUnsafe(ref source, offset).As<TInput, TOutput>();
            return;
        }

        if (Unsafe.SizeOf<TInput>() == sizeof(byte))
        {
            // One byte expands to two identical bytes. Load half a register to fill the output.
            Vector64<byte> bytes = Vector64.LoadUnsafe(ref Unsafe.As<TInput, byte>(ref source), offset);
            Vector128<ushort> words = Vector128.WidenLower(bytes.ToVector128());
            value = ((words << 8) | words).As<ushort, TOutput>();
            return;
        }

        // Round both groups of words before narrowing. Each group fills half the result.
        ref ushort first = ref Unsafe.As<TInput, ushort>(ref source);
        Vector128<ushort> lower = Vector128.LoadUnsafe(ref first, offset);
        Vector128<ushort> upper = Vector128.LoadUnsafe(ref first, offset + (uint)Vector128<ushort>.Count);
        value = Vector128.Narrow(ScaleUnorm16(lower), ScaleUnorm16(upper)).As<byte, TOutput>();
    }

    /// <summary>
    /// Rounds each word to the nearest byte, as <see cref="ColorNumerics.From16BitTo8Bit(ushort)"/>.
    /// </summary>
    /// <remarks>
    /// The input is 257q + r, with a remainder r from 0 to 256. The product of 257 and 255 is 65535.
    /// For a nonzero remainder, the high word of the input times 255 gives q. Subtraction leaves 256q + r.
    /// For a positive multiple of 257, the high word gives q - 1. Subtraction leaves 256q + 1.
    /// After the addition of 127, the high byte increases only for remainders of 129 or more.
    /// The largest sum is 65408, so each lane fits in one unsigned word.
    /// </remarks>
    /// <param name="value">The values, from 0 to 65535, one in each lane.</param>
    /// <returns>The scaled values, from 0 to 255, one in each lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<ushort> ScaleUnorm16(Vector512<ushort> value)
    {
        Vector512<ushort> quotient = Vector512_.MultiplyHigh(value, Vector512.Create((ushort)byte.MaxValue));
        return (value - quotient + Vector512.Create((ushort)127)) >> 8;
    }

    /// <inheritdoc cref="ScaleUnorm16(Vector512{ushort})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<ushort> ScaleUnorm16(Vector256<ushort> value)
    {
        Vector256<ushort> quotient = Vector256_.MultiplyHigh(value, Vector256.Create((ushort)byte.MaxValue));
        return (value - quotient + Vector256.Create((ushort)127)) >> 8;
    }

    /// <inheritdoc cref="ScaleUnorm16(Vector512{ushort})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ushort> ScaleUnorm16(Vector128<ushort> value)
    {
        Vector128<ushort> quotient = Vector128_.MultiplyHigh(value, Vector128.Create((ushort)byte.MaxValue));
        return (value - quotient + Vector128.Create((ushort)127)) >> 8;
    }
}
