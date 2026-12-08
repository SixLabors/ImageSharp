// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Interpolates the full-resolution chroma of one output row from two half-resolution chroma rows.
/// </summary>
/// <remarks>
/// <para>
/// The near chroma row is the one nearer to the output row, and the far chroma row is the other one. Each output chroma
/// sample is the 9:3:3:1 blend of its four nearest chroma samples: weight 9 for the nearest sample, 3 for the near
/// sample on the other side and for the far sample on the same side, and 1 for the diagonal sample.
/// </para>
/// <para>
/// Output pixel 0 and, for an even width, the last output pixel have no chroma neighbor on one side. Repeating the
/// edge sample reduces the blend to the 3:1 vertical blend <c>(3 * near + far + 2) &gt;&gt; 2</c>.
/// </para>
/// <para>
/// Chroma pair x, the samples x and x + 1, gives output pixels 2x + 1 (odd) and 2x + 2 (even). The vector forms
/// compute the blend with one rounding, <c>(sum + 8) &gt;&gt; 4</c>, which is the same value as the two roundings of
/// the scalar form.
/// </para>
/// </remarks>
internal static class ChromaUpsampler
{
    /// <summary>
    /// Interpolates one full-resolution chroma row.
    /// </summary>
    /// <param name="near">The chroma row nearer to the output row.</param>
    /// <param name="far">The other chroma row.</param>
    /// <param name="output">The full-resolution chroma row. Its length is the output width.</param>
    public static void Upsample(ReadOnlySpan<byte> near, ReadOnlySpan<byte> far, Span<byte> output)
    {
        ref byte nearBase = ref MemoryMarshal.GetReference(near);
        ref byte farBase = ref MemoryMarshal.GetReference(far);
        ref byte outputBase = ref MemoryMarshal.GetReference(output);
        int length = output.Length;
        nuint lastPair = (uint)(length - 1) >> 1;
        nuint x = 0;

        outputBase = (byte)Edge(nearBase, farBase);

        // Each vector form reads the chroma at x and x + 1, so x + Count stays at or before the last chroma sample.
        if (Vector512.IsHardwareAccelerated)
        {
            for (; x + (uint)Vector512<ushort>.Count <= lastPair; x += (uint)Vector512<ushort>.Count)
            {
                Interpolate512(ref Unsafe.Add(ref nearBase, x), ref Unsafe.Add(ref farBase, x)).StoreUnsafe(ref outputBase, (2 * x) + 1);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            for (; x + (uint)Vector256<ushort>.Count <= lastPair; x += (uint)Vector256<ushort>.Count)
            {
                Interpolate256(ref Unsafe.Add(ref nearBase, x), ref Unsafe.Add(ref farBase, x)).StoreUnsafe(ref outputBase, (2 * x) + 1);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; x + (uint)Vector128<ushort>.Count <= lastPair; x += (uint)Vector128<ushort>.Count)
            {
                Interpolate128(ref Unsafe.Add(ref nearBase, x), ref Unsafe.Add(ref farBase, x)).StoreUnsafe(ref outputBase, (2 * x) + 1);
            }
        }

        for (; x < lastPair; x++)
        {
            Interpolate(
                Unsafe.Add(ref nearBase, x),
                Unsafe.Add(ref nearBase, x + 1),
                Unsafe.Add(ref farBase, x),
                Unsafe.Add(ref farBase, x + 1),
                out int odd,
                out int even);

            Unsafe.Add(ref outputBase, (2 * x) + 1) = (byte)odd;
            Unsafe.Add(ref outputBase, (2 * x) + 2) = (byte)even;
        }

        if ((length & 1) == 0)
        {
            Unsafe.Add(ref outputBase, (uint)length - 1) = (byte)Edge(Unsafe.Add(ref nearBase, lastPair), Unsafe.Add(ref farBase, lastPair));
        }
    }

    /// <summary>
    /// Gets the chroma of an output pixel at a row edge, which has a chroma neighbor on one side only.
    /// </summary>
    /// <param name="near">The edge sample of the near chroma row.</param>
    /// <param name="far">The edge sample of the far chroma row.</param>
    /// <returns>The 3:1 vertical blend of the two samples.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Edge(int near, int far) => ((3 * near) + far + 2) >> 2;

    /// <summary>
    /// Gets the chroma of the two output pixels between two horizontally adjacent chroma samples.
    /// </summary>
    /// <param name="nearLeft">The left sample of the near chroma row.</param>
    /// <param name="nearRight">The right sample of the near chroma row.</param>
    /// <param name="farLeft">The left sample of the far chroma row.</param>
    /// <param name="farRight">The right sample of the far chroma row.</param>
    /// <param name="odd">The chroma of the left output pixel.</param>
    /// <param name="even">The chroma of the right output pixel.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interpolate(int nearLeft, int nearRight, int farLeft, int farRight, out int odd, out int even)
    {
        // The sum of the four samples plus eight is shared. Each diagonal adds twice its two samples, and the division
        // by eight and the average with the nearest sample give the 9:3:3:1 blend divided by sixteen.
        int roundedSum = nearLeft + nearRight + farLeft + farRight + 8;
        odd = (((roundedSum + (2 * (nearRight + farLeft))) >> 3) + nearLeft) >> 1;
        even = (((roundedSum + (2 * (nearLeft + farRight))) >> 3) + nearRight) >> 1;
    }

    /// <summary>
    /// Interpolates the chroma of 64 output pixels from 33 samples of each chroma row.
    /// </summary>
    /// <param name="near">The left sample of the first chroma pair in the near chroma row.</param>
    /// <param name="far">The left sample of the first chroma pair in the far chroma row.</param>
    /// <returns>The chroma of the output pixels in pixel order, the odd pixel of each pair first.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<byte> Interpolate512(ref byte near, ref byte far)
    {
        (Vector512<ushort> odd, Vector512<ushort> even) = Blend(
            Vector512.WidenLower(Vector512.Create(Vector256.LoadUnsafe(ref near), default)),
            Vector512.WidenLower(Vector512.Create(Vector256.LoadUnsafe(ref near, 1), default)),
            Vector512.WidenLower(Vector512.Create(Vector256.LoadUnsafe(ref far), default)),
            Vector512.WidenLower(Vector512.Create(Vector256.LoadUnsafe(ref far, 1), default)));

        // Both values fit in one byte. The odd pixel goes to the low byte and the even pixel to the high byte, so the
        // little-endian bytes are in pixel order.
        return (odd | (even << 8)).AsByte();
    }

    /// <summary>
    /// Interpolates the chroma of 32 output pixels from 17 samples of each chroma row.
    /// </summary>
    /// <param name="near">The left sample of the first chroma pair in the near chroma row.</param>
    /// <param name="far">The left sample of the first chroma pair in the far chroma row.</param>
    /// <returns>The chroma of the output pixels in pixel order, the odd pixel of each pair first.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<byte> Interpolate256(ref byte near, ref byte far)
    {
        (Vector256<ushort> odd, Vector256<ushort> even) = Blend(
            Vector256.WidenLower(Vector256.Create(Vector128.LoadUnsafe(ref near), default)),
            Vector256.WidenLower(Vector256.Create(Vector128.LoadUnsafe(ref near, 1), default)),
            Vector256.WidenLower(Vector256.Create(Vector128.LoadUnsafe(ref far), default)),
            Vector256.WidenLower(Vector256.Create(Vector128.LoadUnsafe(ref far, 1), default)));

        // The same byte order as the 512-bit form.
        return (odd | (even << 8)).AsByte();
    }

    /// <summary>
    /// Interpolates the chroma of 16 output pixels from 9 samples of each chroma row.
    /// </summary>
    /// <param name="near">The left sample of the first chroma pair in the near chroma row.</param>
    /// <param name="far">The left sample of the first chroma pair in the far chroma row.</param>
    /// <returns>The chroma of the output pixels in pixel order, the odd pixel of each pair first.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Interpolate128(ref byte near, ref byte far)
    {
        // An 8-byte load reads exactly the samples of the eight pairs, so it reads nothing past the second sample.
        (Vector128<ushort> odd, Vector128<ushort> even) = Blend(
            Vector128.WidenLower(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<ulong>(ref near)).AsByte()),
            Vector128.WidenLower(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref near, (nuint)1))).AsByte()),
            Vector128.WidenLower(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<ulong>(ref far)).AsByte()),
            Vector128.WidenLower(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref far, (nuint)1))).AsByte()));

        // The same byte order as the 512-bit form.
        return (odd | (even << 8)).AsByte();
    }

    /// <summary>
    /// Applies the 9:3:3:1 blend to each lane, one chroma pair in each lane.
    /// </summary>
    /// <param name="nearLeft">The left samples of the near chroma row.</param>
    /// <param name="nearRight">The right samples of the near chroma row.</param>
    /// <param name="farLeft">The left samples of the far chroma row.</param>
    /// <param name="farRight">The right samples of the far chroma row.</param>
    /// <returns>The chroma of the odd and even output pixels.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (Vector512<ushort> Odd, Vector512<ushort> Even) Blend(
        Vector512<ushort> nearLeft, Vector512<ushort> nearRight, Vector512<ushort> farLeft, Vector512<ushort> farRight)
    {
        // The weights sum to sixteen. The largest sum is 16 * 255 + 8 = 4088, so the word lanes cannot overflow.
        Vector512<ushort> three = Vector512.Create((ushort)3);
        Vector512<ushort> nine = Vector512.Create((ushort)9);
        Vector512<ushort> bias = Vector512.Create((ushort)8);
        Vector512<ushort> odd = ((nearLeft * nine) + (nearRight * three) + (farLeft * three) + farRight + bias) >> 4;
        Vector512<ushort> even = ((nearLeft * three) + (nearRight * nine) + farLeft + (farRight * three) + bias) >> 4;
        return (odd, even);
    }

    /// <inheritdoc cref="Blend(Vector512{ushort}, Vector512{ushort}, Vector512{ushort}, Vector512{ushort})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (Vector256<ushort> Odd, Vector256<ushort> Even) Blend(
        Vector256<ushort> nearLeft, Vector256<ushort> nearRight, Vector256<ushort> farLeft, Vector256<ushort> farRight)
    {
        Vector256<ushort> three = Vector256.Create((ushort)3);
        Vector256<ushort> nine = Vector256.Create((ushort)9);
        Vector256<ushort> bias = Vector256.Create((ushort)8);
        Vector256<ushort> odd = ((nearLeft * nine) + (nearRight * three) + (farLeft * three) + farRight + bias) >> 4;
        Vector256<ushort> even = ((nearLeft * three) + (nearRight * nine) + farLeft + (farRight * three) + bias) >> 4;
        return (odd, even);
    }

    /// <inheritdoc cref="Blend(Vector512{ushort}, Vector512{ushort}, Vector512{ushort}, Vector512{ushort})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (Vector128<ushort> Odd, Vector128<ushort> Even) Blend(
        Vector128<ushort> nearLeft, Vector128<ushort> nearRight, Vector128<ushort> farLeft, Vector128<ushort> farRight)
    {
        Vector128<ushort> three = Vector128.Create((ushort)3);
        Vector128<ushort> nine = Vector128.Create((ushort)9);
        Vector128<ushort> bias = Vector128.Create((ushort)8);
        Vector128<ushort> odd = ((nearLeft * nine) + (nearRight * three) + (farLeft * three) + farRight + bias) >> 4;
        Vector128<ushort> even = ((nearLeft * three) + (nearRight * nine) + farLeft + (farRight * three) + bias) >> 4;
        return (odd, even);
    }
}
