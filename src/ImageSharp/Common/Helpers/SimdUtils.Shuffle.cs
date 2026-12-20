// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Common.Helpers.Shuffle;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp;

internal static partial class SimdUtils
{
    // Each pair of input registers supplies one register of packed byte triplets.
    private static readonly Vector512<byte> Slice3First = CreateSlice3Indices(0);
    private static readonly Vector512<byte> Slice3Middle = CreateSlice3Indices(1);
    private static readonly Vector512<byte> Slice3Last = CreateSlice3Indices(2);

    /// <summary>
    /// Reorders the four bytes of each pixel and stores all four in <paramref name="destination"/>.
    /// </summary>
    /// <typeparam name="TShuffle">The order of the four components in each pixel.</typeparam>
    /// <param name="source">A row of complete four-byte pixels.</param>
    /// <param name="destination">A span of the same length. Both spans can start at the same address.</param>
    /// <remarks>
    /// The JIT compiles this method separately so a large caller cannot use its inlining budget.
    /// This lets the JIT inline the shuffle and its masks inside the loops.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Shuffle4<TShuffle>(
        ReadOnlySpan<byte> source,
        Span<byte> destination)
        where TShuffle : struct, IComponentShuffle<byte, uint>
    {
        VerifyShuffle4SpanInput(source, destination);

        ref byte sourceBase = ref MemoryMarshal.GetReference(source);
        ref byte destinationBase = ref MemoryMarshal.GetReference(destination);
        nint length = source.Length;
        nint i = 0;

        // Process groups of four at the widest available width. Once the single-register
        // loop consumes the remaining full registers, fewer than two half-width registers remain.
        // Load the full group before writing it so the four shuffles can run independently.
        if (Vector512.IsHardwareAccelerated)
        {
            nint fourVectorsFromEnd = length - (Vector512<byte>.Count * 4);
            for (; i <= fourVectorsFromEnd; i += Vector512<byte>.Count * 4)
            {
                ref byte input = ref Unsafe.Add(ref sourceBase, i);
                ref byte output = ref Unsafe.Add(ref destinationBase, i);
                Vector512<byte> v0 = TShuffle.Invoke(Vector512.LoadUnsafe(ref input));
                Vector512<byte> v1 = TShuffle.Invoke(Vector512.LoadUnsafe(ref input, 64));
                Vector512<byte> v2 = TShuffle.Invoke(Vector512.LoadUnsafe(ref input, 128));
                Vector512<byte> v3 = TShuffle.Invoke(Vector512.LoadUnsafe(ref input, 192));

                v0.StoreUnsafe(ref output);
                v1.StoreUnsafe(ref output, 64);
                v2.StoreUnsafe(ref output, 128);
                v3.StoreUnsafe(ref output, 192);
            }
        }
        else if (Vector256.IsHardwareAccelerated)
        {
            nint fourVectorsFromEnd = length - (Vector256<byte>.Count * 4);
            for (; i <= fourVectorsFromEnd; i += Vector256<byte>.Count * 4)
            {
                ref byte input = ref Unsafe.Add(ref sourceBase, i);
                ref byte output = ref Unsafe.Add(ref destinationBase, i);
                Vector256<byte> v0 = TShuffle.Invoke(Vector256.LoadUnsafe(ref input));
                Vector256<byte> v1 = TShuffle.Invoke(Vector256.LoadUnsafe(ref input, 32));
                Vector256<byte> v2 = TShuffle.Invoke(Vector256.LoadUnsafe(ref input, 64));
                Vector256<byte> v3 = TShuffle.Invoke(Vector256.LoadUnsafe(ref input, 96));

                v0.StoreUnsafe(ref output);
                v1.StoreUnsafe(ref output, 32);
                v2.StoreUnsafe(ref output, 64);
                v3.StoreUnsafe(ref output, 96);
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            nint fourVectorsFromEnd = length - (Vector128<byte>.Count * 4);
            for (; i <= fourVectorsFromEnd; i += Vector128<byte>.Count * 4)
            {
                ref byte input = ref Unsafe.Add(ref sourceBase, i);
                ref byte output = ref Unsafe.Add(ref destinationBase, i);
                Vector128<byte> v0 = TShuffle.Invoke(Vector128.LoadUnsafe(ref input));
                Vector128<byte> v1 = TShuffle.Invoke(Vector128.LoadUnsafe(ref input, 16));
                Vector128<byte> v2 = TShuffle.Invoke(Vector128.LoadUnsafe(ref input, 32));
                Vector128<byte> v3 = TShuffle.Invoke(Vector128.LoadUnsafe(ref input, 48));

                v0.StoreUnsafe(ref output);
                v1.StoreUnsafe(ref output, 16);
                v2.StoreUnsafe(ref output, 32);
                v3.StoreUnsafe(ref output, 48);
            }
        }

        // Use the same byte offset for the remaining registers and the scalar tail.
        if (Vector512.IsHardwareAccelerated)
        {
            nint oneVectorFromEnd = length - Vector512<byte>.Count;
            for (; i <= oneVectorFromEnd; i += Vector512<byte>.Count)
            {
                TShuffle.Invoke(Vector512.LoadUnsafe(ref sourceBase, (nuint)i)).StoreUnsafe(ref destinationBase, (nuint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nint oneVectorFromEnd = length - Vector256<byte>.Count;
            for (; i <= oneVectorFromEnd; i += Vector256<byte>.Count)
            {
                TShuffle.Invoke(Vector256.LoadUnsafe(ref sourceBase, (nuint)i)).StoreUnsafe(ref destinationBase, (nuint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nint oneVectorFromEnd = length - Vector128<byte>.Count;
            for (; i <= oneVectorFromEnd; i += Vector128<byte>.Count)
            {
                TShuffle.Invoke(Vector128.LoadUnsafe(ref sourceBase, (nuint)i)).StoreUnsafe(ref destinationBase, (nuint)i);
            }
        }

        // After the last 128-bit group, at most three pixels remain. Each 32-bit load reads one complete pixel.
        // The scalar operator applies the same component order as the vector mask.
        for (; i < length; i += 4)
        {
            uint packed = Unsafe.As<byte, uint>(ref Unsafe.Add(ref sourceBase, i));
            Unsafe.As<byte, uint>(ref Unsafe.Add(ref destinationBase, i)) = TShuffle.Invoke(packed);
        }
    }

    /// <summary>
    /// Adds a zero fourth component to each byte triplet, applies the shuffle and stores
    /// the first three components of the result.
    /// </summary>
    /// <typeparam name="TShuffle">The order of the four components in each padded pixel.</typeparam>
    /// <param name="source">A row of complete three-byte pixels.</param>
    /// <param name="destination">Space for at least three bytes per pixel. Both spans can start at the same address.</param>
    /// <remarks>
    /// The JIT compiles this method separately so a large caller cannot use its inlining budget.
    /// This lets the JIT inline the shuffle and its masks inside the loops.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Shuffle3<TShuffle>(
        ReadOnlySpan<byte> source,
        Span<byte> destination)
        where TShuffle : struct, IComponentShuffle<byte, uint>
    {
        VerifyShuffle3SpanInput(source, destination);

        ref byte sourceBase = ref MemoryMarshal.GetReference(source);
        ref byte destinationBase = ref MemoryMarshal.GetReference(destination);
        nint length = source.Length;
        nint i = 0;

        // Each mask index selects one input byte. Reorder the indices once so the same
        // shuffle pads and reorders every triplet. A padding index still selects zero.
        Vector128<byte> mask = Vector128.IsHardwareAccelerated
            ? TShuffle.Invoke(GetPad3Mask<byte>())
            : default;

        // Load all three registers before storing any result. This permits an in-place shuffle.
        if (Vector512.IsHardwareAccelerated)
        {
            // Repeat the indices once for this width. Each lane reads 12 bytes of triplets.
            Vector512<byte> indices = Vector512.Create(mask);
            nint threeVectorsFromEnd = length - (Vector512<byte>.Count * 3);

            for (; i <= threeVectorsFromEnd; i += Vector512<byte>.Count * 3)
            {
                ref byte source0 = ref Unsafe.Add(ref sourceBase, i);
                Pad3(
                    Vector512.LoadUnsafe(ref source0),
                    Vector512.LoadUnsafe(ref source0, 64),
                    Vector512.LoadUnsafe(ref source0, 128),
                    indices,
                    out Vector512<byte> v0,
                    out Vector512<byte> v1,
                    out Vector512<byte> v2,
                    out Vector512<byte> v3);

                Slice3(v0, v1, v2, v3, ref Unsafe.Add(ref destinationBase, i));
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            // Repeat the indices once for this width. Each lane reads 12 bytes of triplets.
            Vector256<byte> indices = Vector256.Create(mask);
            nint threeVectorsFromEnd = length - (Vector256<byte>.Count * 3);

            for (; i <= threeVectorsFromEnd; i += Vector256<byte>.Count * 3)
            {
                ref byte source0 = ref Unsafe.Add(ref sourceBase, i);
                Pad3(
                    Vector256.LoadUnsafe(ref source0),
                    Vector256.LoadUnsafe(ref source0, 32),
                    Vector256.LoadUnsafe(ref source0, 64),
                    indices,
                    out Vector256<byte> v0,
                    out Vector256<byte> v1,
                    out Vector256<byte> v2,
                    out Vector256<byte> v3);

                Slice3(v0, v1, v2, v3, ref Unsafe.Add(ref destinationBase, i));
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nint threeVectorsFromEnd = length - (Vector128<byte>.Count * 3);

            for (; i <= threeVectorsFromEnd; i += Vector128<byte>.Count * 3)
            {
                ref byte source0 = ref Unsafe.Add(ref sourceBase, i);
                Pad3(
                    Vector128.LoadUnsafe(ref source0),
                    Vector128.LoadUnsafe(ref source0, 16),
                    Vector128.LoadUnsafe(ref source0, 32),
                    mask,
                    out Vector128<byte> v0,
                    out Vector128<byte> v1,
                    out Vector128<byte> v2,
                    out Vector128<byte> v3);

                Slice3(v0, v1, v2, v3, ref Unsafe.Add(ref destinationBase, i));
            }

            nint oneTailVectorFromEnd = length - Vector128<byte>.Count;

            for (; i <= oneTailVectorFromEnd; i += 12)
            {
                // A single readable register contains four complete triplets plus four bytes from the following
                // pixels. The mask ignores those extra bytes. Slice3 writes only the four results.
                Vector128<byte> pixels = Vector128.ShuffleNative(Vector128.LoadUnsafe(ref sourceBase, (nuint)i), mask);
                Slice3(pixels, ref Unsafe.Add(ref destinationBase, i));
            }
        }

        nint widenedReadEnd = length - 3;

        for (; i < widenedReadEnd; i += 3)
        {
            // The fourth byte belongs to the next pixel. Clear it to match Pad3 when
            // the shuffle moves the fourth component into one of the three output slots.
            uint packed = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref sourceBase, i)) & 0x00FFFFFFU;
            uint shuffled = TShuffle.Invoke(packed);
            StoreLowThreeBytes(ref Unsafe.Add(ref destinationBase, i), shuffled);
        }

        if (i < length)
        {
            // The final triplet has no fourth readable byte, so construct only this terminal pixel.
            uint packed =
                Unsafe.Add(ref sourceBase, i) |
                ((uint)Unsafe.Add(ref sourceBase, i + 1) << 8) |
                ((uint)Unsafe.Add(ref sourceBase, i + 2) << 16);

            uint shuffled = TShuffle.Invoke(packed);
            StoreLowThreeBytes(ref Unsafe.Add(ref destinationBase, i), shuffled);
        }
    }

    /// <summary>
    /// Appends an opaque alpha byte (255) to each triplet before the shuffle.
    /// Stores all four selected components in <paramref name="destination"/>.
    /// </summary>
    /// <typeparam name="TShuffle">The order of the four components in each padded pixel.</typeparam>
    /// <param name="source">A row of complete three-byte pixels.</param>
    /// <param name="destination">A separate span of exactly four bytes per pixel.</param>
    /// <remarks>
    /// The JIT compiles this method separately so a large caller cannot use its inlining budget.
    /// This lets the JIT inline the shuffle and its masks inside the loops.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Pad3Shuffle4<TShuffle>(
        ReadOnlySpan<byte> source,
        Span<byte> destination)
        where TShuffle : struct, IComponentShuffle<byte, uint>
    {
        VerifyPad3Shuffle4SpanInput(source, destination);

        ref byte sourceBase = ref MemoryMarshal.GetReference(source);
        ref byte destinationBase = ref MemoryMarshal.GetReference(destination);
        nint sourceLength = source.Length;
        nint sourceOffset = 0;
        nint destinationOffset = 0;

        // Three input registers hold as many triplets as four output registers hold four-byte pixels.
        // Pad3 clears the high byte of each 32-bit pixel. The mask 0xFF000000 sets this byte to 255 before the shuffle.
        // Both offsets advance by whole registers from their row starts. Neither address needs vector alignment.
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<byte> indices = Vector512.Create(GetPad3Mask<byte>());
            Vector512<byte> opaqueAlpha = Vector512.Create(0xFF000000U).AsByte();
            nint threeVectorsFromEnd = sourceLength - (Vector512<byte>.Count * 3);

            for (; sourceOffset <= threeVectorsFromEnd; sourceOffset += Vector512<byte>.Count * 3, destinationOffset += Vector512<byte>.Count * 4)
            {
                ref byte source0 = ref Unsafe.Add(ref sourceBase, sourceOffset);
                Pad3(
                    Vector512.LoadUnsafe(ref source0),
                    Vector512.LoadUnsafe(ref source0, 64),
                    Vector512.LoadUnsafe(ref source0, 128),
                    indices,
                    out Vector512<byte> v0,
                    out Vector512<byte> v1,
                    out Vector512<byte> v2,
                    out Vector512<byte> v3);

                ref byte destinationRow = ref Unsafe.Add(ref destinationBase, destinationOffset);
                TShuffle.Invoke(v0 | opaqueAlpha).StoreUnsafe(ref destinationRow);
                TShuffle.Invoke(v1 | opaqueAlpha).StoreUnsafe(ref destinationRow, 64);
                TShuffle.Invoke(v2 | opaqueAlpha).StoreUnsafe(ref destinationRow, 128);
                TShuffle.Invoke(v3 | opaqueAlpha).StoreUnsafe(ref destinationRow, 192);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<byte> indices = Vector256.Create(GetPad3Mask<byte>());
            Vector256<byte> opaqueAlpha = Vector256.Create(0xFF000000U).AsByte();
            nint threeVectorsFromEnd = sourceLength - (Vector256<byte>.Count * 3);

            for (; sourceOffset <= threeVectorsFromEnd; sourceOffset += Vector256<byte>.Count * 3, destinationOffset += Vector256<byte>.Count * 4)
            {
                ref byte source0 = ref Unsafe.Add(ref sourceBase, sourceOffset);
                Pad3(
                    Vector256.LoadUnsafe(ref source0),
                    Vector256.LoadUnsafe(ref source0, 32),
                    Vector256.LoadUnsafe(ref source0, 64),
                    indices,
                    out Vector256<byte> v0,
                    out Vector256<byte> v1,
                    out Vector256<byte> v2,
                    out Vector256<byte> v3);

                ref byte destinationRow = ref Unsafe.Add(ref destinationBase, destinationOffset);
                TShuffle.Invoke(v0 | opaqueAlpha).StoreUnsafe(ref destinationRow);
                TShuffle.Invoke(v1 | opaqueAlpha).StoreUnsafe(ref destinationRow, 32);
                TShuffle.Invoke(v2 | opaqueAlpha).StoreUnsafe(ref destinationRow, 64);
                TShuffle.Invoke(v3 | opaqueAlpha).StoreUnsafe(ref destinationRow, 96);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<byte> opaqueAlpha = Vector128.Create(0xFF000000U).AsByte();
            nint threeVectorsFromEnd = sourceLength - (Vector128<byte>.Count * 3);

            for (; sourceOffset <= threeVectorsFromEnd; sourceOffset += Vector128<byte>.Count * 3, destinationOffset += Vector128<byte>.Count * 4)
            {
                ref byte source0 = ref Unsafe.Add(ref sourceBase, sourceOffset);
                Pad3(
                    Vector128.LoadUnsafe(ref source0),
                    Vector128.LoadUnsafe(ref source0, 16),
                    Vector128.LoadUnsafe(ref source0, 32),
                    GetPad3Mask<byte>(),
                    out Vector128<byte> v0,
                    out Vector128<byte> v1,
                    out Vector128<byte> v2,
                    out Vector128<byte> v3);

                ref byte destinationRow = ref Unsafe.Add(ref destinationBase, destinationOffset);
                TShuffle.Invoke(v0 | opaqueAlpha).StoreUnsafe(ref destinationRow);
                TShuffle.Invoke(v1 | opaqueAlpha).StoreUnsafe(ref destinationRow, 16);
                TShuffle.Invoke(v2 | opaqueAlpha).StoreUnsafe(ref destinationRow, 32);
                TShuffle.Invoke(v3 | opaqueAlpha).StoreUnsafe(ref destinationRow, 48);
            }

            nint oneTailVectorFromEnd = sourceLength - Vector128<byte>.Count;

            for (; sourceOffset <= oneTailVectorFromEnd; sourceOffset += 12, destinationOffset += Vector128<byte>.Count)
            {
                // A single readable register contains four complete triplets plus four bytes from the following
                // pixels. The mask ignores those extra bytes.
                Vector128<byte> pixels = Vector128.ShuffleNative(Vector128.LoadUnsafe(ref sourceBase, (nuint)sourceOffset), GetPad3Mask<byte>()) | opaqueAlpha;
                TShuffle.Invoke(pixels).StoreUnsafe(ref destinationBase, (nuint)destinationOffset);
            }
        }

        nint widenedReadEnd = sourceLength - 3;

        for (; sourceOffset < widenedReadEnd; sourceOffset += 3, destinationOffset += 4)
        {
            // The widened load intentionally includes the next pixel's first byte. Replacing that
            // high byte with opaque alpha yields the complete XYZW value with one unaligned read.
            uint packed = Unsafe.As<byte, uint>(ref Unsafe.Add(ref sourceBase, sourceOffset)) | 0xFF000000;
            Unsafe.As<byte, uint>(ref Unsafe.Add(ref destinationBase, destinationOffset)) = TShuffle.Invoke(packed);
        }

        if (sourceOffset < sourceLength)
        {
            // The final triplet cannot use the widened load because no following byte is in range.
            uint packed =
                Unsafe.Add(ref sourceBase, sourceOffset) |
                ((uint)Unsafe.Add(ref sourceBase, sourceOffset + 1) << 8) |
                ((uint)Unsafe.Add(ref sourceBase, sourceOffset + 2) << 16) |
                0xFF000000;

            Unsafe.As<byte, uint>(ref Unsafe.Add(ref destinationBase, destinationOffset)) = TShuffle.Invoke(packed);
        }
    }

    /// <summary>
    /// Converts RGBA vectors to bytes and stores the first three components in the selected order.
    /// </summary>
    /// <typeparam name="TOperator">The operation that converts RGBA components to values from 0 to 255 before rounding.</typeparam>
    /// <typeparam name="TShuffle">The order of the four bytes after rounding.</typeparam>
    /// <param name="source">The RGBA pixels to convert.</param>
    /// <param name="destination">Space for three bytes per pixel. This span must not overlap the source.</param>
    public static void PackByteMagnitudesSlice3<TOperator, TShuffle>(ReadOnlySpan<Vector4> source, Span<byte> destination)
        where TOperator : struct, IRgbaOperator
        where TShuffle : struct, IComponentShuffle<byte, uint>
    {
        ref Vector4 input = ref MemoryMarshal.GetReference(source);
        ref byte output = ref MemoryMarshal.GetReference(destination);
        int i = 0;

        // Four float registers make one RGBA byte register. Each group of four byte registers
        // produces three complete output registers. All offsets count pixels in the original row.
        if (Vector512.IsHardwareAccelerated)
        {
            for (; i <= source.Length - 64; i += 64)
            {
                ref Vector512<float> group = ref Unsafe.As<Vector4, Vector512<float>>(ref Unsafe.Add(ref input, i));
                Shuffle4Slice3<TShuffle>(
                    HwIntrinsics.PackByteMagnitudes<TOperator>(ref group),
                    HwIntrinsics.PackByteMagnitudes<TOperator>(ref Unsafe.Add(ref group, 4)),
                    HwIntrinsics.PackByteMagnitudes<TOperator>(ref Unsafe.Add(ref group, 8)),
                    HwIntrinsics.PackByteMagnitudes<TOperator>(ref Unsafe.Add(ref group, 12)),
                    ref Unsafe.Add(ref output, i * 3));
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            for (; i <= source.Length - 32; i += 32)
            {
                ref Vector256<float> group = ref Unsafe.As<Vector4, Vector256<float>>(ref Unsafe.Add(ref input, i));
                Shuffle4Slice3<TShuffle>(
                    HwIntrinsics.PackByteMagnitudes<TOperator>(ref group),
                    HwIntrinsics.PackByteMagnitudes<TOperator>(ref Unsafe.Add(ref group, 4)),
                    HwIntrinsics.PackByteMagnitudes<TOperator>(ref Unsafe.Add(ref group, 8)),
                    HwIntrinsics.PackByteMagnitudes<TOperator>(ref Unsafe.Add(ref group, 12)),
                    ref Unsafe.Add(ref output, i * 3));
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; i <= source.Length - 16; i += 16)
            {
                ref Vector128<float> group = ref Unsafe.As<Vector4, Vector128<float>>(ref Unsafe.Add(ref input, i));
                Shuffle4Slice3<TShuffle>(
                    HwIntrinsics.PackByteMagnitudes<TOperator>(ref group),
                    HwIntrinsics.PackByteMagnitudes<TOperator>(ref Unsafe.Add(ref group, 4)),
                    HwIntrinsics.PackByteMagnitudes<TOperator>(ref Unsafe.Add(ref group, 8)),
                    HwIntrinsics.PackByteMagnitudes<TOperator>(ref Unsafe.Add(ref group, 12)),
                    ref Unsafe.Add(ref output, i * 3));
            }

            // Four pixels need exactly twelve bytes, even at the end of the row.
            for (; i <= source.Length - 4; i += 4)
            {
                ref Vector128<float> group = ref Unsafe.As<Vector4, Vector128<float>>(ref Unsafe.Add(ref input, i));
                Vector128<byte> rgba = HwIntrinsics.PackByteMagnitudes<TOperator>(ref group);
                Slice3(TShuffle.Invoke(rgba), ref Unsafe.Add(ref output, i * 3));
            }
        }

        // The scalar path uses the same operator and writes only the first three selected bytes.
        for (; i < source.Length; i++)
        {
            uint rgba = PackByteMagnitudes(Apply<TOperator>(source[i]));
            StoreLowThreeBytes(ref Unsafe.Add(ref output, i * 3), TShuffle.Invoke(rgba));
        }
    }

    /// <summary>
    /// Orders 64 RGBA pixels and stores the first three selected components of each pixel.
    /// </summary>
    /// <typeparam name="TShuffle">The order of the four input bytes per pixel.</typeparam>
    /// <param name="value0">Pixels 0 to 15.</param>
    /// <param name="value1">Pixels 16 to 31.</param>
    /// <param name="value2">Pixels 32 to 47.</param>
    /// <param name="value3">Pixels 48 to 63.</param>
    /// <param name="destinationRow">The first of 192 writable bytes.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Shuffle4Slice3<TShuffle>(
        Vector512<byte> value0,
        Vector512<byte> value1,
        Vector512<byte> value2,
        Vector512<byte> value3,
        ref byte destinationRow)
        where TShuffle : struct, IComponentShuffle<byte, uint>
        => Slice3(
            TShuffle.Invoke(value0),
            TShuffle.Invoke(value1),
            TShuffle.Invoke(value2),
            TShuffle.Invoke(value3),
            ref destinationRow);

    /// <summary>
    /// Orders 32 RGBA pixels and stores the first three selected components of each pixel.
    /// </summary>
    /// <typeparam name="TShuffle">The order of the four input bytes per pixel.</typeparam>
    /// <param name="value0">Pixels 0 to 7.</param>
    /// <param name="value1">Pixels 8 to 15.</param>
    /// <param name="value2">Pixels 16 to 23.</param>
    /// <param name="value3">Pixels 24 to 31.</param>
    /// <param name="destinationRow">The first of 96 writable bytes.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Shuffle4Slice3<TShuffle>(
        Vector256<byte> value0,
        Vector256<byte> value1,
        Vector256<byte> value2,
        Vector256<byte> value3,
        ref byte destinationRow)
        where TShuffle : struct, IComponentShuffle<byte, uint>
        => Slice3(
            TShuffle.Invoke(value0),
            TShuffle.Invoke(value1),
            TShuffle.Invoke(value2),
            TShuffle.Invoke(value3),
            ref destinationRow);

    /// <summary>
    /// Orders 16 RGBA pixels and stores the first three selected components of each pixel.
    /// </summary>
    /// <typeparam name="TShuffle">The order of the four input bytes per pixel.</typeparam>
    /// <param name="value0">Pixels 0 to 3.</param>
    /// <param name="value1">Pixels 4 to 7.</param>
    /// <param name="value2">Pixels 8 to 11.</param>
    /// <param name="value3">Pixels 12 to 15.</param>
    /// <param name="destinationRow">The first of 48 writable bytes.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Shuffle4Slice3<TShuffle>(
        Vector128<byte> value0,
        Vector128<byte> value1,
        Vector128<byte> value2,
        Vector128<byte> value3,
        ref byte destinationRow)
        where TShuffle : struct, IComponentShuffle<byte, uint>
        => Slice3(
            TShuffle.Invoke(value0),
            TShuffle.Invoke(value1),
            TShuffle.Invoke(value2),
            TShuffle.Invoke(value3),
            ref destinationRow);

    /// <summary>
    /// Reorders the four bytes of each pixel and stores the first three selected components.
    /// </summary>
    /// <typeparam name="TShuffle">The order of the four components in each pixel.</typeparam>
    /// <param name="source">A row of complete four-byte pixels.</param>
    /// <param name="destination">A row of complete triplets with space for each source pixel. Both spans can start at the same address.</param>
    /// <remarks>
    /// The JIT compiles this method separately so a large caller cannot use its inlining budget.
    /// This lets the JIT inline the shuffle and its masks inside the loops.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Shuffle4Slice3<TShuffle>(
        ReadOnlySpan<byte> source,
        Span<byte> destination)
        where TShuffle : struct, IComponentShuffle<byte, uint>
    {
        VerifyShuffle4Slice3SpanInput(source, destination);

        ref byte sourceBase = ref MemoryMarshal.GetReference(source);
        ref byte destinationBase = ref MemoryMarshal.GetReference(destination);
        nint sourceLength = source.Length;
        nint sourceOffset = 0;
        nint destinationOffset = 0;

        // Each iteration loads four full registers before it writes three packed registers.
        // When both rows start at the same address, the write ends before the next unread pixel.
        // The same rule applies to each smaller register width and the scalar tail.
        if (Vector512.IsHardwareAccelerated)
        {
            nint fourVectorsFromEnd = sourceLength - (Vector512<byte>.Count * 4);

            for (; sourceOffset <= fourVectorsFromEnd; sourceOffset += Vector512<byte>.Count * 4, destinationOffset += Vector512<byte>.Count * 3)
            {
                ref byte source0 = ref Unsafe.Add(ref sourceBase, sourceOffset);
                Shuffle4Slice3<TShuffle>(
                    Vector512.LoadUnsafe(ref source0),
                    Vector512.LoadUnsafe(ref source0, 64),
                    Vector512.LoadUnsafe(ref source0, 128),
                    Vector512.LoadUnsafe(ref source0, 192),
                    ref Unsafe.Add(ref destinationBase, destinationOffset));
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nint fourVectorsFromEnd = sourceLength - (Vector256<byte>.Count * 4);

            for (; sourceOffset <= fourVectorsFromEnd; sourceOffset += Vector256<byte>.Count * 4, destinationOffset += Vector256<byte>.Count * 3)
            {
                ref byte source0 = ref Unsafe.Add(ref sourceBase, sourceOffset);
                Shuffle4Slice3<TShuffle>(
                    Vector256.LoadUnsafe(ref source0),
                    Vector256.LoadUnsafe(ref source0, 32),
                    Vector256.LoadUnsafe(ref source0, 64),
                    Vector256.LoadUnsafe(ref source0, 96),
                    ref Unsafe.Add(ref destinationBase, destinationOffset));
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nint fourVectorsFromEnd = sourceLength - (Vector128<byte>.Count * 4);

            for (; sourceOffset <= fourVectorsFromEnd; sourceOffset += Vector128<byte>.Count * 4, destinationOffset += Vector128<byte>.Count * 3)
            {
                ref byte source0 = ref Unsafe.Add(ref sourceBase, sourceOffset);
                Shuffle4Slice3<TShuffle>(
                    Vector128.LoadUnsafe(ref source0),
                    Vector128.LoadUnsafe(ref source0, 16),
                    Vector128.LoadUnsafe(ref source0, 32),
                    Vector128.LoadUnsafe(ref source0, 48),
                    ref Unsafe.Add(ref destinationBase, destinationOffset));
            }

            nint oneTailVectorFromEnd = sourceLength - Vector128<byte>.Count;

            for (; sourceOffset <= oneTailVectorFromEnd; sourceOffset += Vector128<byte>.Count, destinationOffset += 12)
            {
                // Slice3 writes the four triplets as exactly twelve bytes.
                Vector128<byte> pixels = TShuffle.Invoke(Vector128.LoadUnsafe(ref sourceBase, (nuint)sourceOffset));
                Slice3(pixels, ref Unsafe.Add(ref destinationBase, destinationOffset));
            }
        }
        else
        {
            nint fourPixelsFromEnd = sourceLength - 16;

            for (; sourceOffset <= fourPixelsFromEnd; sourceOffset += 16, destinationOffset += 12)
            {
                // Transform four complete pixels before the first three-byte store. Keeping the source
                // values in registers avoids reloads after an in-place shrinking destination advances.
                uint packed0 = TShuffle.Invoke(Unsafe.As<byte, uint>(ref Unsafe.Add(ref sourceBase, sourceOffset)));
                uint packed1 = TShuffle.Invoke(Unsafe.As<byte, uint>(ref Unsafe.Add(ref sourceBase, sourceOffset + 4)));
                uint packed2 = TShuffle.Invoke(Unsafe.As<byte, uint>(ref Unsafe.Add(ref sourceBase, sourceOffset + 8)));
                uint packed3 = TShuffle.Invoke(Unsafe.As<byte, uint>(ref Unsafe.Add(ref sourceBase, sourceOffset + 12)));

                StoreLowThreeBytes(ref Unsafe.Add(ref destinationBase, destinationOffset), packed0);
                StoreLowThreeBytes(ref Unsafe.Add(ref destinationBase, destinationOffset + 3), packed1);
                StoreLowThreeBytes(ref Unsafe.Add(ref destinationBase, destinationOffset + 6), packed2);
                StoreLowThreeBytes(ref Unsafe.Add(ref destinationBase, destinationOffset + 9), packed3);
            }
        }

        for (; sourceOffset < sourceLength; sourceOffset += 4, destinationOffset += 3)
        {
            uint packed = TShuffle.Invoke(Unsafe.As<byte, uint>(ref Unsafe.Add(ref sourceBase, sourceOffset)));
            StoreLowThreeBytes(ref Unsafe.Add(ref destinationBase, destinationOffset), packed);
        }
    }

    /// <summary>
    /// Pads each pair of components with two zero components. The two results keep pixel order.
    /// </summary>
    /// <typeparam name="T">The component type, byte or unsigned word.</typeparam>
    /// <param name="source">The packed pairs.</param>
    /// <param name="lower">The first half of the pixels.</param>
    /// <param name="upper">The second half of the pixels.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Pad2<T>(Vector128<T> source, out Vector128<byte> lower, out Vector128<byte> upper)
        where T : unmanaged
    {
        // Widen the pair as a unit. [X, Y] becomes [X, Y, 0, 0] without scaling either value.
        // Return bytes so the caller can shuffle whole components with its layout mask.
        if (Unsafe.SizeOf<T>() == sizeof(byte))
        {
            lower = Vector128.WidenLower(source.AsUInt16()).AsByte();
            upper = Vector128.WidenUpper(source.AsUInt16()).AsByte();
        }
        else
        {
            lower = Vector128.WidenLower(source.AsUInt32()).AsByte();
            upper = Vector128.WidenUpper(source.AsUInt32()).AsByte();
        }
    }

    /// <summary>
    /// Pads each pair of components with two zero components. The two results keep pixel order.
    /// </summary>
    /// <typeparam name="T">The component type, byte or unsigned word.</typeparam>
    /// <param name="source">The packed pairs.</param>
    /// <param name="lower">The first half of the pixels.</param>
    /// <param name="upper">The second half of the pixels.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Pad2<T>(Vector256<T> source, out Vector256<byte> lower, out Vector256<byte> upper)
        where T : unmanaged
    {
        // Widen the pair as a unit. [X, Y] becomes [X, Y, 0, 0] without scaling either value.
        // Return bytes so the caller can shuffle whole components with its layout mask.
        if (Unsafe.SizeOf<T>() == sizeof(byte))
        {
            lower = Vector256.WidenLower(source.AsUInt16()).AsByte();
            upper = Vector256.WidenUpper(source.AsUInt16()).AsByte();
        }
        else
        {
            lower = Vector256.WidenLower(source.AsUInt32()).AsByte();
            upper = Vector256.WidenUpper(source.AsUInt32()).AsByte();
        }
    }

    /// <summary>
    /// Pads each pair of components with two zero components. The two results keep pixel order.
    /// </summary>
    /// <typeparam name="T">The component type, byte or unsigned word.</typeparam>
    /// <param name="source">The packed pairs.</param>
    /// <param name="lower">The first half of the pixels.</param>
    /// <param name="upper">The second half of the pixels.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Pad2<T>(Vector512<T> source, out Vector512<byte> lower, out Vector512<byte> upper)
        where T : unmanaged
    {
        // Widen the pair as a unit. [X, Y] becomes [X, Y, 0, 0] without scaling either value.
        // Return bytes so the caller can shuffle whole components with its layout mask.
        if (Unsafe.SizeOf<T>() == sizeof(byte))
        {
            lower = Vector512.WidenLower(source.AsUInt16()).AsByte();
            upper = Vector512.WidenUpper(source.AsUInt16()).AsByte();
        }
        else
        {
            lower = Vector512.WidenLower(source.AsUInt32()).AsByte();
            upper = Vector512.WidenUpper(source.AsUInt32()).AsByte();
        }
    }

    /// <summary>
    /// Gets the mask that inserts a zero component after each triplet in a 128-bit lane.
    /// </summary>
    /// <typeparam name="T">The component type, byte or unsigned word.</typeparam>
    /// <returns>The byte indices that expand 12 packed bytes to 16 bytes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> GetPad3Mask<T>()
        where T : unmanaged

        // Index 0x80 clears a byte. Each lane holds four byte triplets or two word triplets.
        => Unsafe.SizeOf<T>() == sizeof(byte)
            ? Vector128.Create(0, 1, 2, 0x80, 3, 4, 5, 0x80, 6, 7, 8, 0x80, 9, 10, 11, 0x80)
            : Vector128.Create(0, 1, 2, 3, 4, 5, 0x80, 0x80, 6, 7, 8, 9, 10, 11, 0x80, 0x80);

    /// <summary>
    /// Gets the mask that removes the fourth component of each pixel in a 128-bit lane.
    /// </summary>
    /// <typeparam name="T">The component type, byte or unsigned word.</typeparam>
    /// <returns>The byte indices that pack the triplets into the first 12 bytes of the lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> GetSlice3Mask<T>()
        where T : unmanaged

        // Keep both bytes of each word together. Index 0x80 clears the last four bytes.
        => Unsafe.SizeOf<T>() == sizeof(byte)
            ? Vector128.Create(0, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14, 0x80, 0x80, 0x80, 0x80)
            : Vector128.Create(0, 1, 2, 3, 4, 5, 8, 9, 10, 11, 12, 13, 0x80, 0x80, 0x80, 0x80);

    /// <summary>
    /// Expands three packed registers into four. The mask selects the positions of the three components and the zero padding.
    /// </summary>
    /// <typeparam name="T">The component type, byte or unsigned word.</typeparam>
    /// <param name="source0">Source bytes 0 to 15.</param>
    /// <param name="source1">Source bytes 16 to 31.</param>
    /// <param name="source2">Source bytes 32 to 47.</param>
    /// <param name="mask">The byte indices that expand 12 source bytes in each 128-bit lane.</param>
    /// <param name="pixels0">The padded source bytes 0 to 11.</param>
    /// <param name="pixels1">The padded source bytes 12 to 23.</param>
    /// <param name="pixels2">The padded source bytes 24 to 35.</param>
    /// <param name="pixels3">The padded source bytes 36 to 47.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Pad3<T>(
        Vector128<T> source0,
        Vector128<T> source1,
        Vector128<T> source2,
        Vector128<byte> mask,
        out Vector128<byte> pixels0,
        out Vector128<byte> pixels1,
        out Vector128<byte> pixels2,
        out Vector128<byte> pixels3)
        where T : unmanaged
    {
        // Each 128-bit lane needs 12 consecutive bytes. The four groups start at offsets 0, 12, 24 and 36.
        // AlignRight joins the two groups that cross register boundaries. A shift moves the last group to byte zero.
        // The mask now reads the same byte positions in all four registers.
        pixels0 = Vector128.ShuffleNative(source0.AsByte(), mask);
        pixels1 = Vector128.ShuffleNative(Vector128_.AlignRight(source1.AsByte(), source0.AsByte(), 12), mask);
        pixels2 = Vector128.ShuffleNative(Vector128_.AlignRight(source2.AsByte(), source1.AsByte(), 8), mask);
        pixels3 = Vector128.ShuffleNative(Vector128_.ShiftRightBytesInVector(source2.AsByte(), 4), mask);
    }

    /// <summary>
    /// Expands three packed registers into four. The mask selects the positions of the three components and the zero padding.
    /// </summary>
    /// <typeparam name="T">The component type, byte or unsigned word.</typeparam>
    /// <param name="source0">Source bytes 0 to 31.</param>
    /// <param name="source1">Source bytes 32 to 63.</param>
    /// <param name="source2">Source bytes 64 to 95.</param>
    /// <param name="mask">The byte indices that expand 12 source bytes in each 128-bit lane.</param>
    /// <param name="pixels0">The padded source bytes 0 to 23.</param>
    /// <param name="pixels1">The padded source bytes 24 to 47.</param>
    /// <param name="pixels2">The padded source bytes 48 to 71.</param>
    /// <param name="pixels3">The padded source bytes 72 to 95.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Pad3<T>(
        Vector256<T> source0,
        Vector256<T> source1,
        Vector256<T> source2,
        Vector256<byte> mask,
        out Vector256<byte> pixels0,
        out Vector256<byte> pixels1,
        out Vector256<byte> pixels2,
        out Vector256<byte> pixels3)
        where T : unmanaged
    {
        // Each output register needs six 32-bit elements. Each 128-bit lane takes three and repeats the third as a placeholder.
        // Indices 0 to 7 select the first input register. Indices 8 to 15 select the second.
        // The byte mask ignores the placeholder and adds a zero component to each triplet.
        Vector256<int> s0 = source0.AsInt32();
        Vector256<int> s1 = source1.AsInt32();
        Vector256<int> s2 = source2.AsInt32();

        pixels0 = Vector256_.ShufflePerLane(Vector256_.PermuteVar8x32x2(s0, Vector256.Create(0, 1, 2, 2, 3, 4, 5, 5), s1).AsByte(), mask);
        pixels1 = Vector256_.ShufflePerLane(Vector256_.PermuteVar8x32x2(s0, Vector256.Create(6, 7, 8, 8, 9, 10, 11, 11), s1).AsByte(), mask);
        pixels2 = Vector256_.ShufflePerLane(Vector256_.PermuteVar8x32x2(s1, Vector256.Create(4, 5, 6, 6, 7, 8, 9, 9), s2).AsByte(), mask);
        pixels3 = Vector256_.ShufflePerLane(Vector256_.PermuteVar8x32x2(s1, Vector256.Create(10, 11, 12, 12, 13, 14, 15, 15), s2).AsByte(), mask);
    }

    /// <summary>
    /// Expands three packed registers into four. The mask selects the positions of the three components and the zero padding.
    /// </summary>
    /// <typeparam name="T">The component type, byte or unsigned word.</typeparam>
    /// <param name="source0">Source bytes 0 to 63.</param>
    /// <param name="source1">Source bytes 64 to 127.</param>
    /// <param name="source2">Source bytes 128 to 191.</param>
    /// <param name="mask">The byte indices that expand 12 source bytes in each 128-bit lane.</param>
    /// <param name="pixels0">The padded source bytes 0 to 47.</param>
    /// <param name="pixels1">The padded source bytes 48 to 95.</param>
    /// <param name="pixels2">The padded source bytes 96 to 143.</param>
    /// <param name="pixels3">The padded source bytes 144 to 191.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Pad3<T>(
        Vector512<T> source0,
        Vector512<T> source1,
        Vector512<T> source2,
        Vector512<byte> mask,
        out Vector512<byte> pixels0,
        out Vector512<byte> pixels1,
        out Vector512<byte> pixels2,
        out Vector512<byte> pixels3)
        where T : unmanaged
    {
        // Each output register needs twelve 32-bit elements. Each 128-bit lane takes three and repeats the third as a placeholder.
        // Indices 0 to 15 select the first input register. Indices 16 to 31 select the second.
        // The byte mask ignores the placeholder and adds a zero component to each triplet.
        Vector512<int> s0 = source0.AsInt32();
        Vector512<int> s1 = source1.AsInt32();
        Vector512<int> s2 = source2.AsInt32();

        Vector512<int> order0 = Vector512.Create(0, 1, 2, 2, 3, 4, 5, 5, 6, 7, 8, 8, 9, 10, 11, 11);
        Vector512<int> order1 = Vector512.Create(12, 13, 14, 14, 15, 16, 17, 17, 18, 19, 20, 20, 21, 22, 23, 23);
        Vector512<int> order2 = Vector512.Create(8, 9, 10, 10, 11, 12, 13, 13, 14, 15, 16, 16, 17, 18, 19, 19);
        Vector512<int> order3 = Vector512.Create(20, 21, 22, 22, 23, 24, 25, 25, 26, 27, 28, 28, 29, 30, 31, 31);

        pixels0 = Vector512_.ShufflePerLane(Vector512_.PermuteVar16x32x2(s0, order0, s1).AsByte(), mask);
        pixels1 = Vector512_.ShufflePerLane(Vector512_.PermuteVar16x32x2(s0, order1, s1).AsByte(), mask);
        pixels2 = Vector512_.ShufflePerLane(Vector512_.PermuteVar16x32x2(s1, order2, s2).AsByte(), mask);
        pixels3 = Vector512_.ShufflePerLane(Vector512_.PermuteVar16x32x2(s1, order3, s2).AsByte(), mask);
    }

    /// <summary>
    /// Removes the fourth component from each pixel. Four registers fill three packed registers in pixel order.
    /// </summary>
    /// <typeparam name="T">The component type, byte or unsigned word.</typeparam>
    /// <param name="pixels0">The first register of lanes.</param>
    /// <param name="pixels1">The second register of lanes.</param>
    /// <param name="pixels2">The third register of lanes.</param>
    /// <param name="pixels3">The fourth register of lanes.</param>
    /// <param name="destination">The first byte of the three packed registers to store.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Slice3<T>(
        Vector128<T> pixels0,
        Vector128<T> pixels1,
        Vector128<T> pixels2,
        Vector128<T> pixels3,
        ref byte destination)
        where T : unmanaged
    {
        // Each group keeps 12 bytes. The standard mask puts them in bytes 0 to 11 of the odd groups.
        Vector128<byte> mask = GetSlice3Mask<T>();

        // The second mask puts the even groups in bytes 4 to 15. Adjacent groups now meet at a register boundary.
        // The three outputs take 12 + 4, 8 + 8 and 4 + 12 bytes from successive pairs.
        // Only the middle pair needs extra shifts to close the gap between its two groups.
        Vector128<byte> endMask = Unsafe.SizeOf<T>() == sizeof(byte)
            ? Vector128.Create(0x80, 0x80, 0x80, 0x80, 0, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14)
            : Vector128.Create(0x80, 0x80, 0x80, 0x80, 0, 1, 2, 3, 4, 5, 8, 9, 10, 11, 12, 13);

        Vector128<byte> v0 = Vector128.ShuffleNative(pixels0.AsByte(), endMask);
        Vector128<byte> v1 = Vector128.ShuffleNative(pixels1.AsByte(), mask);
        Vector128<byte> v2 = Vector128.ShuffleNative(pixels2.AsByte(), endMask);
        Vector128<byte> v3 = Vector128.ShuffleNative(pixels3.AsByte(), mask);

        Vector128<byte> destination0 = Vector128_.AlignRight(v1, v0, 4);
        Vector128<byte> destination1 = Vector128_.AlignRight(Vector128_.ShiftRightBytesInVector(v2, 4), Vector128_.ShiftLeftBytesInVector(v1, 4), 8);
        Vector128<byte> destination2 = Vector128_.AlignRight(v3, v2, 12);

        destination0.StoreUnsafe(ref destination);
        destination1.StoreUnsafe(ref destination, 16);
        destination2.StoreUnsafe(ref destination, 32);
    }

    /// <summary>
    /// Removes the fourth component from each pixel. Four registers fill three packed registers in pixel order.
    /// </summary>
    /// <typeparam name="T">The component type, byte or unsigned word.</typeparam>
    /// <param name="pixels0">The first register of lanes.</param>
    /// <param name="pixels1">The second register of lanes.</param>
    /// <param name="pixels2">The third register of lanes.</param>
    /// <param name="pixels3">The fourth register of lanes.</param>
    /// <param name="destination">The first byte of the three packed registers to store.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Slice3<T>(
        Vector256<T> pixels0,
        Vector256<T> pixels1,
        Vector256<T> pixels2,
        Vector256<T> pixels3,
        ref byte destination)
        where T : unmanaged
    {
        // The mask keeps 12 bytes in each 128-bit lane. The fourth 32-bit element of each lane contains padding.
        // Each permutation skips the padding and combines two adjacent inputs to fill one output register.
        // Indices 0 to 7 select the first input. Indices 8 to 15 select the second.
        Vector128<byte> mask = GetSlice3Mask<T>();
        Vector256<int> v0 = Vector256_.ShufflePerLane(pixels0.AsByte(), mask).AsInt32();
        Vector256<int> v1 = Vector256_.ShufflePerLane(pixels1.AsByte(), mask).AsInt32();
        Vector256<int> v2 = Vector256_.ShufflePerLane(pixels2.AsByte(), mask).AsInt32();
        Vector256<int> v3 = Vector256_.ShufflePerLane(pixels3.AsByte(), mask).AsInt32();

        Vector256<byte> destination0 = Vector256_.PermuteVar8x32x2(v0, Vector256.Create(0, 1, 2, 4, 5, 6, 8, 9), v1).AsByte();
        Vector256<byte> destination1 = Vector256_.PermuteVar8x32x2(v1, Vector256.Create(2, 4, 5, 6, 8, 9, 10, 12), v2).AsByte();
        Vector256<byte> destination2 = Vector256_.PermuteVar8x32x2(v2, Vector256.Create(5, 6, 8, 9, 10, 12, 13, 14), v3).AsByte();

        destination0.StoreUnsafe(ref destination);
        destination1.StoreUnsafe(ref destination, 32);
        destination2.StoreUnsafe(ref destination, 64);
    }

    /// <summary>
    /// Removes the fourth component from each pixel. Four registers fill three packed registers in pixel order.
    /// </summary>
    /// <typeparam name="T">The component type, byte or unsigned word.</typeparam>
    /// <param name="pixels0">The first register of lanes.</param>
    /// <param name="pixels1">The second register of lanes.</param>
    /// <param name="pixels2">The third register of lanes.</param>
    /// <param name="pixels3">The fourth register of lanes.</param>
    /// <param name="destination">The first byte of the three packed registers to store.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Slice3<T>(
        Vector512<T> pixels0,
        Vector512<T> pixels1,
        Vector512<T> pixels2,
        Vector512<T> pixels3,
        ref byte destination)
        where T : unmanaged
    {
        if (Avx512Vbmi.IsSupported && Unsafe.SizeOf<T>() == sizeof(byte))
        {
            // Each packed register needs bytes from two adjacent inputs. Some triplets cross an output register boundary.
            // VBMI selects individual bytes across both inputs in one step, so no separate lane shuffle is necessary.
            Avx512Vbmi.PermuteVar64x8x2(pixels0.AsByte(), Slice3First, pixels1.AsByte()).StoreUnsafe(ref destination);
            Avx512Vbmi.PermuteVar64x8x2(pixels1.AsByte(), Slice3Middle, pixels2.AsByte()).StoreUnsafe(ref destination, 64);
            Avx512Vbmi.PermuteVar64x8x2(pixels2.AsByte(), Slice3Last, pixels3.AsByte()).StoreUnsafe(ref destination, 128);
            return;
        }

        // The mask keeps 12 bytes in each 128-bit lane. The fourth 32-bit element of each lane contains padding.
        // Each permutation skips the padding and combines two adjacent inputs to fill one output register.
        // Indices 0 to 15 select the first input. Indices 16 to 31 select the second.
        Vector128<byte> mask = GetSlice3Mask<T>();
        Vector512<int> v0 = Vector512_.ShufflePerLane(pixels0.AsByte(), mask).AsInt32();
        Vector512<int> v1 = Vector512_.ShufflePerLane(pixels1.AsByte(), mask).AsInt32();
        Vector512<int> v2 = Vector512_.ShufflePerLane(pixels2.AsByte(), mask).AsInt32();
        Vector512<int> v3 = Vector512_.ShufflePerLane(pixels3.AsByte(), mask).AsInt32();

        Vector512<int> order0 = Vector512.Create(0, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14, 16, 17, 18, 20);
        Vector512<int> order1 = Vector512.Create(5, 6, 8, 9, 10, 12, 13, 14, 16, 17, 18, 20, 21, 22, 24, 25);
        Vector512<int> order2 = Vector512.Create(10, 12, 13, 14, 16, 17, 18, 20, 21, 22, 24, 25, 26, 28, 29, 30);

        Vector512<byte> destination0 = Vector512_.PermuteVar16x32x2(v0, order0, v1).AsByte();
        Vector512<byte> destination1 = Vector512_.PermuteVar16x32x2(v1, order1, v2).AsByte();
        Vector512<byte> destination2 = Vector512_.PermuteVar16x32x2(v2, order2, v3).AsByte();

        destination0.StoreUnsafe(ref destination);
        destination1.StoreUnsafe(ref destination, 64);
        destination2.StoreUnsafe(ref destination, 128);
    }

    /// <summary>
    /// Stores the first three components of each pixel in one register.
    /// </summary>
    /// <typeparam name="T">The component type, byte or unsigned word.</typeparam>
    /// <param name="source">Four pixels with byte components or two pixels with word components.</param>
    /// <param name="destination">The first destination byte. Exactly 12 bytes are written.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Slice3<T>(Vector128<T> source, ref byte destination)
        where T : unmanaged
    {
        // Slice3 puts the twelve bytes at the start of the register. One 64-bit and one 32-bit store write them.
        Vector128<byte> sliced = Vector128.ShuffleNative(source.AsByte(), GetSlice3Mask<T>());
        Unsafe.WriteUnaligned(ref destination, sliced.AsUInt64().ToScalar());
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref destination, 8), sliced.AsUInt32().GetElement(2));
    }

    /// <summary>
    /// Writes the low three bytes of a packed pixel.
    /// </summary>
    /// <remarks>
    /// A 16-bit store writes bytes 0 and 1. A byte store writes byte 2.
    /// These stores let the JIT keep the value in a register without a stack copy or a write to the next pixel.
    /// </remarks>
    /// <param name="destination">The first destination byte.</param>
    /// <param name="value">The packed pixel. Bytes 0 to 2 are written in little-endian order.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StoreLowThreeBytes(ref byte destination, uint value)
    {
        Unsafe.As<byte, ushort>(ref destination) = (ushort)value;
        Unsafe.Add(ref destination, 2) = (byte)(value >> 16);
    }

    /// <summary>
    /// Gets the byte indices for one of the three output registers of packed triplets.
    /// </summary>
    /// <param name="register">The output register index, from zero to two.</param>
    /// <returns>Indices relative to the start of the corresponding pair of input registers.</returns>
    private static Vector512<byte> CreateSlice3Indices(int register)
    {
        // Skip one input byte for each complete output triplet. Count from the start of the row because triplets can cross registers.
        // Each input pair starts at the same byte offset as its output register.
        // For example, output byte 64 follows 21 complete triplets and selects byte 21 of the second input pair.
        InlineArray64<byte> indices = default;
        int offset = register * Vector512<byte>.Count;
        for (int i = 0; i < Vector512<byte>.Count; i++)
        {
            indices[i] = (byte)(i + ((offset + i) / 3));
        }

        return Vector512.LoadUnsafe(ref indices[0]);
    }

    /// <summary>
    /// Checks in debug builds that the spans of a 4-component shuffle have the same length, a multiple of 4.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="source">The source span.</param>
    /// <param name="destination">The destination span.</param>
    [Conditional("DEBUG")]
    private static void VerifyShuffle4SpanInput<T>(ReadOnlySpan<T> source, ReadOnlySpan<T> destination)
        where T : struct
    {
        DebugGuard.IsTrue(
            source.Length == destination.Length,
            nameof(source),
            "Input spans must be of same length!");

        DebugGuard.IsTrue(
            source.Length % 4 == 0,
            nameof(source),
            "Input spans must be divisible by 4!");
    }

    /// <summary>
    /// Checks in debug builds that the source of a 3-component shuffle fits the destination and is a multiple of 3.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="source">The source span.</param>
    /// <param name="destination">The destination span.</param>
    [Conditional("DEBUG")]
    private static void VerifyShuffle3SpanInput<T>(ReadOnlySpan<T> source, ReadOnlySpan<T> destination)
        where T : struct
    {
        DebugGuard.IsTrue(
            source.Length <= destination.Length,
            nameof(source),
            "Source should fit into destination!");

        DebugGuard.IsTrue(
            source.Length % 3 == 0,
            nameof(source),
            "Input spans must be divisible by 3!");
    }

    /// <summary>
    /// Checks in debug builds that 3-byte source pixels and 4-byte destination pixels have the same pixel count.
    /// </summary>
    /// <param name="source">The source span.</param>
    /// <param name="destination">The destination span.</param>
    [Conditional("DEBUG")]
    private static void VerifyPad3Shuffle4SpanInput(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        DebugGuard.IsTrue(
            source.Length % 3 == 0,
            nameof(source),
            "Input span must be divisible by 3!");

        DebugGuard.IsTrue(
            destination.Length % 4 == 0,
            nameof(destination),
            "Output span must be divisible by 4!");

        DebugGuard.IsTrue(
            source.Length / 3 == destination.Length / 4,
            nameof(source),
            "Input span must be 3/4 the length of the output span!");
    }

    /// <summary>
    /// Checks in debug builds that 4-byte source pixels fit the 3-byte destination pixels.
    /// </summary>
    /// <param name="source">The source span.</param>
    /// <param name="destination">The destination span.</param>
    [Conditional("DEBUG")]
    private static void VerifyShuffle4Slice3SpanInput(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        DebugGuard.IsTrue(
            source.Length % 4 == 0,
            nameof(source),
            "Input span must be divisible by 4!");

        DebugGuard.IsTrue(
            destination.Length % 3 == 0,
            nameof(destination),
            "Output span must be divisible by 3!");

        DebugGuard.IsTrue(
            destination.Length / 3 >= source.Length / 4,
            nameof(source),
            "Output span must be at least 3/4 the length of the input span!");
    }

    public static class Shuffle
    {
        public const byte MMShuffle0000 = 0b00000000;
        public const byte MMShuffle0001 = 0b00000001;
        public const byte MMShuffle0002 = 0b00000010;
        public const byte MMShuffle0003 = 0b00000011;
        public const byte MMShuffle0010 = 0b00000100;
        public const byte MMShuffle0011 = 0b00000101;
        public const byte MMShuffle0012 = 0b00000110;
        public const byte MMShuffle0013 = 0b00000111;
        public const byte MMShuffle0020 = 0b00001000;
        public const byte MMShuffle0021 = 0b00001001;
        public const byte MMShuffle0022 = 0b00001010;
        public const byte MMShuffle0023 = 0b00001011;
        public const byte MMShuffle0030 = 0b00001100;
        public const byte MMShuffle0031 = 0b00001101;
        public const byte MMShuffle0032 = 0b00001110;
        public const byte MMShuffle0033 = 0b00001111;
        public const byte MMShuffle0100 = 0b00010000;
        public const byte MMShuffle0101 = 0b00010001;
        public const byte MMShuffle0102 = 0b00010010;
        public const byte MMShuffle0103 = 0b00010011;
        public const byte MMShuffle0110 = 0b00010100;
        public const byte MMShuffle0111 = 0b00010101;
        public const byte MMShuffle0112 = 0b00010110;
        public const byte MMShuffle0113 = 0b00010111;
        public const byte MMShuffle0120 = 0b00011000;
        public const byte MMShuffle0121 = 0b00011001;
        public const byte MMShuffle0122 = 0b00011010;
        public const byte MMShuffle0123 = 0b00011011;
        public const byte MMShuffle0130 = 0b00011100;
        public const byte MMShuffle0131 = 0b00011101;
        public const byte MMShuffle0132 = 0b00011110;
        public const byte MMShuffle0133 = 0b00011111;
        public const byte MMShuffle0200 = 0b00100000;
        public const byte MMShuffle0201 = 0b00100001;
        public const byte MMShuffle0202 = 0b00100010;
        public const byte MMShuffle0203 = 0b00100011;
        public const byte MMShuffle0210 = 0b00100100;
        public const byte MMShuffle0211 = 0b00100101;
        public const byte MMShuffle0212 = 0b00100110;
        public const byte MMShuffle0213 = 0b00100111;
        public const byte MMShuffle0220 = 0b00101000;
        public const byte MMShuffle0221 = 0b00101001;
        public const byte MMShuffle0222 = 0b00101010;
        public const byte MMShuffle0223 = 0b00101011;
        public const byte MMShuffle0230 = 0b00101100;
        public const byte MMShuffle0231 = 0b00101101;
        public const byte MMShuffle0232 = 0b00101110;
        public const byte MMShuffle0233 = 0b00101111;
        public const byte MMShuffle0300 = 0b00110000;
        public const byte MMShuffle0301 = 0b00110001;
        public const byte MMShuffle0302 = 0b00110010;
        public const byte MMShuffle0303 = 0b00110011;
        public const byte MMShuffle0310 = 0b00110100;
        public const byte MMShuffle0311 = 0b00110101;
        public const byte MMShuffle0312 = 0b00110110;
        public const byte MMShuffle0313 = 0b00110111;
        public const byte MMShuffle0320 = 0b00111000;
        public const byte MMShuffle0321 = 0b00111001;
        public const byte MMShuffle0322 = 0b00111010;
        public const byte MMShuffle0323 = 0b00111011;
        public const byte MMShuffle0330 = 0b00111100;
        public const byte MMShuffle0331 = 0b00111101;
        public const byte MMShuffle0332 = 0b00111110;
        public const byte MMShuffle0333 = 0b00111111;
        public const byte MMShuffle1000 = 0b01000000;
        public const byte MMShuffle1001 = 0b01000001;
        public const byte MMShuffle1002 = 0b01000010;
        public const byte MMShuffle1003 = 0b01000011;
        public const byte MMShuffle1010 = 0b01000100;
        public const byte MMShuffle1011 = 0b01000101;
        public const byte MMShuffle1012 = 0b01000110;
        public const byte MMShuffle1013 = 0b01000111;
        public const byte MMShuffle1020 = 0b01001000;
        public const byte MMShuffle1021 = 0b01001001;
        public const byte MMShuffle1022 = 0b01001010;
        public const byte MMShuffle1023 = 0b01001011;
        public const byte MMShuffle1030 = 0b01001100;
        public const byte MMShuffle1031 = 0b01001101;
        public const byte MMShuffle1032 = 0b01001110;
        public const byte MMShuffle1033 = 0b01001111;
        public const byte MMShuffle1100 = 0b01010000;
        public const byte MMShuffle1101 = 0b01010001;
        public const byte MMShuffle1102 = 0b01010010;
        public const byte MMShuffle1103 = 0b01010011;
        public const byte MMShuffle1110 = 0b01010100;
        public const byte MMShuffle1111 = 0b01010101;
        public const byte MMShuffle1112 = 0b01010110;
        public const byte MMShuffle1113 = 0b01010111;
        public const byte MMShuffle1120 = 0b01011000;
        public const byte MMShuffle1121 = 0b01011001;
        public const byte MMShuffle1122 = 0b01011010;
        public const byte MMShuffle1123 = 0b01011011;
        public const byte MMShuffle1130 = 0b01011100;
        public const byte MMShuffle1131 = 0b01011101;
        public const byte MMShuffle1132 = 0b01011110;
        public const byte MMShuffle1133 = 0b01011111;
        public const byte MMShuffle1200 = 0b01100000;
        public const byte MMShuffle1201 = 0b01100001;
        public const byte MMShuffle1202 = 0b01100010;
        public const byte MMShuffle1203 = 0b01100011;
        public const byte MMShuffle1210 = 0b01100100;
        public const byte MMShuffle1211 = 0b01100101;
        public const byte MMShuffle1212 = 0b01100110;
        public const byte MMShuffle1213 = 0b01100111;
        public const byte MMShuffle1220 = 0b01101000;
        public const byte MMShuffle1221 = 0b01101001;
        public const byte MMShuffle1222 = 0b01101010;
        public const byte MMShuffle1223 = 0b01101011;
        public const byte MMShuffle1230 = 0b01101100;
        public const byte MMShuffle1231 = 0b01101101;
        public const byte MMShuffle1232 = 0b01101110;
        public const byte MMShuffle1233 = 0b01101111;
        public const byte MMShuffle1300 = 0b01110000;
        public const byte MMShuffle1301 = 0b01110001;
        public const byte MMShuffle1302 = 0b01110010;
        public const byte MMShuffle1303 = 0b01110011;
        public const byte MMShuffle1310 = 0b01110100;
        public const byte MMShuffle1311 = 0b01110101;
        public const byte MMShuffle1312 = 0b01110110;
        public const byte MMShuffle1313 = 0b01110111;
        public const byte MMShuffle1320 = 0b01111000;
        public const byte MMShuffle1321 = 0b01111001;
        public const byte MMShuffle1322 = 0b01111010;
        public const byte MMShuffle1323 = 0b01111011;
        public const byte MMShuffle1330 = 0b01111100;
        public const byte MMShuffle1331 = 0b01111101;
        public const byte MMShuffle1332 = 0b01111110;
        public const byte MMShuffle1333 = 0b01111111;
        public const byte MMShuffle2000 = 0b10000000;
        public const byte MMShuffle2001 = 0b10000001;
        public const byte MMShuffle2002 = 0b10000010;
        public const byte MMShuffle2003 = 0b10000011;
        public const byte MMShuffle2010 = 0b10000100;
        public const byte MMShuffle2011 = 0b10000101;
        public const byte MMShuffle2012 = 0b10000110;
        public const byte MMShuffle2013 = 0b10000111;
        public const byte MMShuffle2020 = 0b10001000;
        public const byte MMShuffle2021 = 0b10001001;
        public const byte MMShuffle2022 = 0b10001010;
        public const byte MMShuffle2023 = 0b10001011;
        public const byte MMShuffle2030 = 0b10001100;
        public const byte MMShuffle2031 = 0b10001101;
        public const byte MMShuffle2032 = 0b10001110;
        public const byte MMShuffle2033 = 0b10001111;
        public const byte MMShuffle2100 = 0b10010000;
        public const byte MMShuffle2101 = 0b10010001;
        public const byte MMShuffle2102 = 0b10010010;
        public const byte MMShuffle2103 = 0b10010011;
        public const byte MMShuffle2110 = 0b10010100;
        public const byte MMShuffle2111 = 0b10010101;
        public const byte MMShuffle2112 = 0b10010110;
        public const byte MMShuffle2113 = 0b10010111;
        public const byte MMShuffle2120 = 0b10011000;
        public const byte MMShuffle2121 = 0b10011001;
        public const byte MMShuffle2122 = 0b10011010;
        public const byte MMShuffle2123 = 0b10011011;
        public const byte MMShuffle2130 = 0b10011100;
        public const byte MMShuffle2131 = 0b10011101;
        public const byte MMShuffle2132 = 0b10011110;
        public const byte MMShuffle2133 = 0b10011111;
        public const byte MMShuffle2200 = 0b10100000;
        public const byte MMShuffle2201 = 0b10100001;
        public const byte MMShuffle2202 = 0b10100010;
        public const byte MMShuffle2203 = 0b10100011;
        public const byte MMShuffle2210 = 0b10100100;
        public const byte MMShuffle2211 = 0b10100101;
        public const byte MMShuffle2212 = 0b10100110;
        public const byte MMShuffle2213 = 0b10100111;
        public const byte MMShuffle2220 = 0b10101000;
        public const byte MMShuffle2221 = 0b10101001;
        public const byte MMShuffle2222 = 0b10101010;
        public const byte MMShuffle2223 = 0b10101011;
        public const byte MMShuffle2230 = 0b10101100;
        public const byte MMShuffle2231 = 0b10101101;
        public const byte MMShuffle2232 = 0b10101110;
        public const byte MMShuffle2233 = 0b10101111;
        public const byte MMShuffle2300 = 0b10110000;
        public const byte MMShuffle2301 = 0b10110001;
        public const byte MMShuffle2302 = 0b10110010;
        public const byte MMShuffle2303 = 0b10110011;
        public const byte MMShuffle2310 = 0b10110100;
        public const byte MMShuffle2311 = 0b10110101;
        public const byte MMShuffle2312 = 0b10110110;
        public const byte MMShuffle2313 = 0b10110111;
        public const byte MMShuffle2320 = 0b10111000;
        public const byte MMShuffle2321 = 0b10111001;
        public const byte MMShuffle2322 = 0b10111010;
        public const byte MMShuffle2323 = 0b10111011;
        public const byte MMShuffle2330 = 0b10111100;
        public const byte MMShuffle2331 = 0b10111101;
        public const byte MMShuffle2332 = 0b10111110;
        public const byte MMShuffle2333 = 0b10111111;
        public const byte MMShuffle3000 = 0b11000000;
        public const byte MMShuffle3001 = 0b11000001;
        public const byte MMShuffle3002 = 0b11000010;
        public const byte MMShuffle3003 = 0b11000011;
        public const byte MMShuffle3010 = 0b11000100;
        public const byte MMShuffle3011 = 0b11000101;
        public const byte MMShuffle3012 = 0b11000110;
        public const byte MMShuffle3013 = 0b11000111;
        public const byte MMShuffle3020 = 0b11001000;
        public const byte MMShuffle3021 = 0b11001001;
        public const byte MMShuffle3022 = 0b11001010;
        public const byte MMShuffle3023 = 0b11001011;
        public const byte MMShuffle3030 = 0b11001100;
        public const byte MMShuffle3031 = 0b11001101;
        public const byte MMShuffle3032 = 0b11001110;
        public const byte MMShuffle3033 = 0b11001111;
        public const byte MMShuffle3100 = 0b11010000;
        public const byte MMShuffle3101 = 0b11010001;
        public const byte MMShuffle3102 = 0b11010010;
        public const byte MMShuffle3103 = 0b11010011;
        public const byte MMShuffle3110 = 0b11010100;
        public const byte MMShuffle3111 = 0b11010101;
        public const byte MMShuffle3112 = 0b11010110;
        public const byte MMShuffle3113 = 0b11010111;
        public const byte MMShuffle3120 = 0b11011000;
        public const byte MMShuffle3121 = 0b11011001;
        public const byte MMShuffle3122 = 0b11011010;
        public const byte MMShuffle3123 = 0b11011011;
        public const byte MMShuffle3130 = 0b11011100;
        public const byte MMShuffle3131 = 0b11011101;
        public const byte MMShuffle3132 = 0b11011110;
        public const byte MMShuffle3133 = 0b11011111;
        public const byte MMShuffle3200 = 0b11100000;
        public const byte MMShuffle3201 = 0b11100001;
        public const byte MMShuffle3202 = 0b11100010;
        public const byte MMShuffle3203 = 0b11100011;
        public const byte MMShuffle3210 = 0b11100100;
        public const byte MMShuffle3211 = 0b11100101;
        public const byte MMShuffle3212 = 0b11100110;
        public const byte MMShuffle3213 = 0b11100111;
        public const byte MMShuffle3220 = 0b11101000;
        public const byte MMShuffle3221 = 0b11101001;
        public const byte MMShuffle3222 = 0b11101010;
        public const byte MMShuffle3223 = 0b11101011;
        public const byte MMShuffle3230 = 0b11101100;
        public const byte MMShuffle3231 = 0b11101101;
        public const byte MMShuffle3232 = 0b11101110;
        public const byte MMShuffle3233 = 0b11101111;
        public const byte MMShuffle3300 = 0b11110000;
        public const byte MMShuffle3301 = 0b11110001;
        public const byte MMShuffle3302 = 0b11110010;
        public const byte MMShuffle3303 = 0b11110011;
        public const byte MMShuffle3310 = 0b11110100;
        public const byte MMShuffle3311 = 0b11110101;
        public const byte MMShuffle3312 = 0b11110110;
        public const byte MMShuffle3313 = 0b11110111;
        public const byte MMShuffle3320 = 0b11111000;
        public const byte MMShuffle3321 = 0b11111001;
        public const byte MMShuffle3322 = 0b11111010;
        public const byte MMShuffle3323 = 0b11111011;
        public const byte MMShuffle3330 = 0b11111100;
        public const byte MMShuffle3331 = 0b11111101;
        public const byte MMShuffle3332 = 0b11111110;
        public const byte MMShuffle3333 = 0b11111111;

        /// <summary>
        /// Makes the control byte of an x86 shuffle from four 2-bit element indices, as the <c>_MM_SHUFFLE</c> macro does.
        /// </summary>
        /// <param name="p3">The source index of element 3.</param>
        /// <param name="p2">The source index of element 2.</param>
        /// <param name="p1">The source index of element 1.</param>
        /// <param name="p0">The source index of element 0.</param>
        /// <returns>The control byte. Bits 6 and 7 hold p3, bits 4 and 5 hold p2, bits 2 and 3 hold p1, and bits 0 and 1 hold p0.</returns>
        [MethodImpl(InliningOptions.ShortMethod)]
        public static byte MMShuffle(byte p3, byte p2, byte p1, byte p0)
            => (byte)((p3 << 6) | (p2 << 4) | (p1 << 2) | p0);

        /// <summary>
        /// Gets the source index for one output position in a four-component shuffle.
        /// </summary>
        /// <param name="control">The control byte from <see cref="MMShuffle"/>.</param>
        /// <param name="position">The output position, from 0 to 3.</param>
        /// <returns>The source index, from 0 to 3.</returns>
        [MethodImpl(InliningOptions.ShortMethod)]
        public static int GetSourceIndex(byte control, int position)
            => (control >> (position * 2)) & 3;

        /// <summary>
        /// Gets the four 2-bit element indices of an x86 shuffle control byte. This is the inverse of <see cref="MMShuffle"/>.
        /// </summary>
        /// <param name="control">The control byte.</param>
        /// <param name="p3">The source index of element 3, from bits 6 and 7.</param>
        /// <param name="p2">The source index of element 2, from bits 4 and 5.</param>
        /// <param name="p1">The source index of element 1, from bits 2 and 3.</param>
        /// <param name="p0">The source index of element 0, from bits 0 and 1.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public static void InverseMMShuffle(
            byte control,
            out uint p3,
            out uint p2,
            out uint p1,
            out uint p0)
        {
            p3 = (uint)GetSourceIndex(control, 3);
            p2 = (uint)GetSourceIndex(control, 2);
            p1 = (uint)GetSourceIndex(control, 1);
            p0 = (uint)GetSourceIndex(control, 0);
        }
    }
}
