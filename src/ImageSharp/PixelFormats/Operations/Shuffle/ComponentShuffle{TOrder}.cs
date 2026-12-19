// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Common.Helpers.Shuffle;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Shuffle;

/// <summary>
/// Uses the same indices for a single pixel and each group of pixels in a register.
/// </summary>
/// <remarks>
/// Each 128-bit lane contains four pixels with byte components, two with word components or one with 32-bit components.
/// Each mask moves all bytes of a component together. Wider registers repeat the mask in each 128-bit lane.
/// </remarks>
/// <typeparam name="TOrder">The source indices in output order.</typeparam>
internal readonly struct ComponentShuffle<TOrder>
    : IComponentShuffle<byte, uint>, IComponentShuffle<ushort, ulong>, PixelOperations.IRgbaOperator
    where TOrder : struct, IComponentOrder
{
    private static readonly Vector128<byte> ByteMask = CreateMask(1);
    private static readonly Vector128<byte> WordMask = CreateMask(2);
    private static readonly Vector128<byte> DWordMask = CreateMask(4);

    /// <inheritdoc/>
    public static bool IsIdentity { get; } = TOrder.Order == SimdUtils.Shuffle.MMShuffle3210;

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Invoke(uint source)

        // These common orders need only integer operations for one pixel. All other
        // orders use the same SIMD mask as a row when the CPU supports it.
        => TOrder.Order switch
        {
            SimdUtils.Shuffle.MMShuffle3210 => source,
            SimdUtils.Shuffle.MMShuffle3012 => ZYXWShuffle4.Invoke(source),
            SimdUtils.Shuffle.MMShuffle2103 => WXYZShuffle4.Invoke(source),
            SimdUtils.Shuffle.MMShuffle0321 => YZWXShuffle4.Invoke(source),
            SimdUtils.Shuffle.MMShuffle0123 => WZYXShuffle4.Invoke(source),
            SimdUtils.Shuffle.MMShuffle1230 => XWZYShuffle4.Invoke(source),
            _ => Vector128.IsHardwareAccelerated
                ? Invoke(Vector128.CreateScalar(source).AsByte()).AsUInt32().ToScalar()
                : (uint)ShuffleScalar(source, 8),
        };

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Invoke(ulong source)
        => TOrder.Order switch
        {
            SimdUtils.Shuffle.MMShuffle3210 => source,

            // Keep Y and W in place. Rotate the two remaining words by half a pixel to swap X and Z.
            SimdUtils.Shuffle.MMShuffle3012 => (source & 0xFFFF0000FFFF0000UL) | BitOperations.RotateLeft(source & 0x0000FFFF0000FFFFUL, 32),
            _ => Vector128.IsHardwareAccelerated
                ? Invoke(Vector128.CreateScalar(source).AsUInt16()).AsUInt64().ToScalar()
                : ShuffleScalar(source, 16),
        };

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Invoke(Vector128<byte> source)
        => IsIdentity ? source : Vector128.ShuffleNative(source, ByteMask);

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<byte> Invoke(Vector256<byte> source)
        => IsIdentity ? source : Vector256_.ShufflePerLane(source, ByteMask);

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<byte> Invoke(Vector512<byte> source)
        => IsIdentity ? source : Vector512_.ShufflePerLane(source, ByteMask);

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ushort> Invoke(Vector128<ushort> source)
        => IsIdentity ? source : Vector128.ShuffleNative(source.AsByte(), WordMask).AsUInt16();

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ushort> Invoke(Vector256<ushort> source)
        => IsIdentity ? source : Vector256_.ShufflePerLane(source.AsByte(), WordMask).AsUInt16();

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ushort> Invoke(Vector512<ushort> source)
        => IsIdentity ? source : Vector512_.ShufflePerLane(source.AsByte(), WordMask).AsUInt16();

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 Apply(Vector4 source)
    {
        Invoke(ref source.X, ref source.Y, ref source.Z, ref source.W);
        return source;
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Apply(Vector128<float> source)
        => IsIdentity ? source : Vector128.ShuffleNative(source.AsByte(), DWordMask).AsSingle();

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Apply(Vector256<float> source)
        => IsIdentity ? source : Vector256_.ShufflePerLane(source.AsByte(), DWordMask).AsSingle();

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Apply(Vector512<float> source)
        => IsIdentity ? source : Vector512_.ShufflePerLane(source.AsByte(), DWordMask).AsSingle();

    /// <summary>
    /// Reorders four separate components or four planes. A plane can be a vector or a span of samples from one channel.
    /// </summary>
    /// <typeparam name="T">The component or plane type.</typeparam>
    /// <param name="x">The first component.</param>
    /// <param name="y">The second component.</param>
    /// <param name="z">The third component.</param>
    /// <param name="w">The fourth component.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Invoke<T>(ref T x, ref T y, ref T z, ref T w)
        where T : allows ref struct
    {
        if (IsIdentity)
        {
            return;
        }

        // Save the inputs before the first assignment. For spans, this moves only the references and lengths.
        SimdUtils.Shuffle.InverseMMShuffle(TOrder.Order, out uint p3, out uint p2, out uint p1, out uint p0);
        T first = x;
        T second = y;
        T third = z;
        T fourth = w;
        x = Select(p0, first, second, third, fourth);
        y = Select(p1, first, second, third, fourth);
        z = Select(p2, first, second, third, fourth);
        w = Select(p3, first, second, third, fourth);
    }

    /// <summary>
    /// Selects one of the four inputs for a position in the output.
    /// </summary>
    /// <typeparam name="T">The component or plane type.</typeparam>
    /// <param name="index">The input position.</param>
    /// <param name="x">The first input.</param>
    /// <param name="y">The second input.</param>
    /// <param name="z">The third input.</param>
    /// <param name="w">The fourth input.</param>
    /// <returns>The selected input.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T Select<T>(uint index, T x, T y, T z, T w)
        where T : allows ref struct
        => index switch
        {
            0 => x,
            1 => y,
            2 => z,
            _ => w,
        };

    /// <summary>
    /// Moves each complete component of a single pixel to its output position.
    /// </summary>
    /// <param name="source">The four packed components.</param>
    /// <param name="bits">The width of each component in bits.</param>
    /// <returns>The reordered pixel.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong ShuffleScalar(ulong source, int bits)
    {
        // Use the same indices as the SIMD masks when the CPU cannot shuffle a register.
        ulong mask = (1UL << bits) - 1;
        ulong result = 0;
        for (int i = 0; i < 4; i++)
        {
            int index = SimdUtils.Shuffle.GetSourceIndex(TOrder.Order, i);
            ulong component = (source >> (index * bits)) & mask;
            result |= component << (i * bits);
        }

        return result;
    }

    /// <summary>
    /// Repeats the component permutation within one 128-bit lane.
    /// </summary>
    /// <param name="width">The number of bytes in one component.</param>
    /// <returns>The source byte index of each output byte.</returns>
    private static Vector128<byte> CreateMask(int width)
    {
        // A lane holds four byte pixels, two word pixels or one pixel with 32-bit components.
        // Move all bytes of each component together. This also preserves IEEE bit patterns.
        InlineArray16<byte> indices = default;
        for (int i = 0; i < 16; i++)
        {
            // The index i counts bytes. Shift it by whole components to keep the byte offset within the component.
            int component = (i / width) % 4;
            int index = SimdUtils.Shuffle.GetSourceIndex(TOrder.Order, component);
            indices[i] = (byte)(i + ((index - component) * width));
        }

        return Vector128.LoadUnsafe(ref indices[0]);
    }
}
