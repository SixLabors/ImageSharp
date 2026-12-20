// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.PixelFormats.Operations.Shuffle;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.FloatingPoint;

/// <summary>
/// Reads and writes one to four half-precision components in the order declared by the pixel.
/// Missing colors read as zero. Missing alpha reads as one.
/// </summary>
/// <remarks>
/// Declare the components in storage order in <see cref="PixelComponentInfo"/>. Store them consecutively without padding.
/// Specify <see cref="PixelColorRange.Extended"/> for native floating-point values.
/// For colors multiplied by alpha, use <see cref="AssociatedHalfPixelOperations{TPixel}"/>.
/// </remarks>
/// <typeparam name="TPixel">The half-precision pixel format.</typeparam>
public class HalfPixelOperations<TPixel> : FloatingPointPixelOperations<TPixel, Half>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <summary>
    /// Gets the bits for absent components. If the pixel omits alpha, the last word supplies one.
    /// </summary>
    private static ulong Padding { get; } = PixelInfo.AlphaRepresentation == PixelAlphaRepresentation.None
        ? (ulong)HalfTypeHelper.Pack(1F) << 48
        : 0;

    /// <summary>
    /// Reads the stored words and returns their values in RGBA order.
    /// </summary>
    /// <param name="source">The stored pixel.</param>
    /// <returns>The components in native units.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector4 ReadHalf(TPixel source)
    {
        ulong words = LoadPackedComponents(source) | Padding;
        words = ComponentShuffle<ReadOrder<TPixel>>.Invoke(words);
        return new Vector4(
            HalfTypeHelper.Unpack((ushort)words),
            HalfTypeHelper.Unpack((ushort)(words >> 16)),
            HalfTypeHelper.Unpack((ushort)(words >> 32)),
            HalfTypeHelper.Unpack((ushort)(words >> 48)));
    }

    /// <summary>
    /// Rounds RGBA components to half precision and stores the selected words.
    /// </summary>
    /// <param name="value">The RGBA components in native units.</param>
    /// <returns>The stored pixel.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TPixel WriteHalf(Vector4 value)
    {
        ulong words = HalfTypeHelper.Pack(value.X) |
            ((ulong)HalfTypeHelper.Pack(value.Y) << 16) |
            ((ulong)HalfTypeHelper.Pack(value.Z) << 32) |
            ((ulong)HalfTypeHelper.Pack(value.W) << 48);

        words = ComponentShuffle<WriteOrder<TPixel>>.Invoke(words);
        return StorePackedComponents<TPixel>(words);
    }

    /// <summary>
    /// Unpacks half-precision pixels and applies <typeparamref name="TOperator"/> in registers.
    /// </summary>
    /// <typeparam name="TOperator">The register-level alpha and companding operator.</typeparam>
    /// <param name="source">The stored half-precision pixels.</param>
    /// <param name="destination">Four output components per source pixel.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected sealed override void Unpack<TOperator>(ReadOnlySpan<TPixel> source, Span<Vector4> destination)
    {
        ref ushort sourceBase = ref Unsafe.As<TPixel, ushort>(ref MemoryMarshal.GetReference(source));
        Span<float> components = MemoryMarshal.Cast<Vector4, float>(destination);
        ref float destinationBase = ref MemoryMarshal.GetReference(components);
        int componentCount = Unsafe.SizeOf<TPixel>() / sizeof(ushort);
        int i = 0;

        // One register of half values expands into two float registers. Each pair holds eight pixels at 512 bits,
        // four at 256 bits or two at 128 bits. Each output pixel occupies four floats.
        // Divide the output index by four to get the pixel index. Multiply by the stored width to get the source word index.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint vectorCount = components[i..].Vector512Count() / 2;

            for (nuint vectorIndex = 0; vectorIndex < vectorCount; vectorIndex++, i += Vector512<ushort>.Count)
            {
                nuint sourceOffset = ((nuint)i / 4) * (uint)componentCount;
                Load16BitComponents(ref sourceBase, sourceOffset, componentCount, out Vector512<ushort> packed);
                packed = ComponentShuffle<ReadOrder<TPixel>>.Invoke(packed | Vector512.Create(Padding).AsUInt16());
                (Vector512<float> lower, Vector512<float> upper) = HalfTypeHelper.Unpack(packed);
                Vector512.StoreUnsafe(TOperator.Apply(lower), ref destinationBase, (nuint)i);
                Vector512.StoreUnsafe(TOperator.Apply(upper), ref destinationBase, (nuint)(i + Vector512<float>.Count));
            }
        }

        // Continue at the first unconverted pixel. Smaller registers never read beyond the remaining complete pixels.
        if (Vector256.IsHardwareAccelerated)
        {
            nuint vectorCount = components[i..].Vector256Count() / 2;

            for (nuint vectorIndex = 0; vectorIndex < vectorCount; vectorIndex++, i += Vector256<ushort>.Count)
            {
                nuint sourceOffset = ((nuint)i / 4) * (uint)componentCount;
                Load16BitComponents(ref sourceBase, sourceOffset, componentCount, out Vector256<ushort> packed);
                packed = ComponentShuffle<ReadOrder<TPixel>>.Invoke(packed | Vector256.Create(Padding).AsUInt16());
                (Vector256<float> lower, Vector256<float> upper) = HalfTypeHelper.Unpack(packed);
                Vector256.StoreUnsafe(TOperator.Apply(lower), ref destinationBase, (nuint)i);
                Vector256.StoreUnsafe(TOperator.Apply(upper), ref destinationBase, (nuint)(i + Vector256<float>.Count));
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint vectorCount = components[i..].Vector128Count() / 2;

            for (nuint vectorIndex = 0; vectorIndex < vectorCount; vectorIndex++, i += Vector128<ushort>.Count)
            {
                nuint sourceOffset = ((nuint)i / 4) * (uint)componentCount;
                Load16BitComponents(ref sourceBase, sourceOffset, componentCount, out Vector128<ushort> packed);
                packed = ComponentShuffle<ReadOrder<TPixel>>.Invoke(packed | Vector128.Create(Padding).AsUInt16());
                (Vector128<float> lower, Vector128<float> upper) = HalfTypeHelper.Unpack(packed);
                Vector128.StoreUnsafe(TOperator.Apply(lower), ref destinationBase, (nuint)i);
                Vector128.StoreUnsafe(TOperator.Apply(upper), ref destinationBase, (nuint)(i + Vector128<float>.Count));
            }
        }

        // The remaining pixels use the same defaults and operation as the full groups.
        for (int pixel = i / 4; pixel < source.Length; pixel++)
        {
            destination[pixel] = Apply<TOperator>(ReadHalf(source[pixel]));
        }
    }

    /// <summary>
    /// Applies <typeparamref name="TOperator"/> and packs RGBA components into half-precision storage in one pass with no intermediate row.
    /// </summary>
    /// <typeparam name="TOperator">The operator applied to each pixel before half-precision packing.</typeparam>
    /// <param name="source">The complete RGBA component groups.</param>
    /// <param name="destination">The pixels in storage order.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected sealed override void Pack<TOperator>(ReadOnlySpan<Vector4> source, Span<TPixel> destination)
    {
        ReadOnlySpan<float> components = MemoryMarshal.Cast<Vector4, float>(source);
        ref float sourceBase = ref MemoryMarshal.GetReference(components);
        ref ushort destinationBase = ref Unsafe.As<TPixel, ushort>(ref MemoryMarshal.GetReference(destination));
        int componentCount = Unsafe.SizeOf<TPixel>() / sizeof(ushort);
        int i = 0;

        // Each pack consumes two float registers and produces one ushort register.
        // The write shuffle puts the stored words first. The store removes any padding.
        // Convert the float index to pixels before multiplying by the stored width.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint vectorCount = components[i..].Vector512Count() / 2;

            for (nuint vectorIndex = 0; vectorIndex < vectorCount; vectorIndex++, i += Vector512<ushort>.Count)
            {
                Vector512<float> lower = TOperator.Apply(Vector512.LoadUnsafe(ref sourceBase, (nuint)i));
                Vector512<float> upper = TOperator.Apply(Vector512.LoadUnsafe(ref sourceBase, (nuint)(i + Vector512<float>.Count)));
                Vector512<ushort> packed = HalfTypeHelper.Pack(lower, upper);
                nuint destinationOffset = ((nuint)i / 4) * (uint)componentCount;
                Store16BitComponents(ComponentShuffle<WriteOrder<TPixel>>.Invoke(packed), ref destinationBase, destinationOffset, componentCount);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint vectorCount = components[i..].Vector256Count() / 2;

            for (nuint vectorIndex = 0; vectorIndex < vectorCount; vectorIndex++, i += Vector256<ushort>.Count)
            {
                Vector256<float> lower = TOperator.Apply(Vector256.LoadUnsafe(ref sourceBase, (nuint)i));
                Vector256<float> upper = TOperator.Apply(Vector256.LoadUnsafe(ref sourceBase, (nuint)(i + Vector256<float>.Count)));
                Vector256<ushort> packed = HalfTypeHelper.Pack(lower, upper);
                nuint destinationOffset = ((nuint)i / 4) * (uint)componentCount;
                Store16BitComponents(ComponentShuffle<WriteOrder<TPixel>>.Invoke(packed), ref destinationBase, destinationOffset, componentCount);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint vectorCount = components[i..].Vector128Count() / 2;

            for (nuint vectorIndex = 0; vectorIndex < vectorCount; vectorIndex++, i += Vector128<ushort>.Count)
            {
                Vector128<float> lower = TOperator.Apply(Vector128.LoadUnsafe(ref sourceBase, (nuint)i));
                Vector128<float> upper = TOperator.Apply(Vector128.LoadUnsafe(ref sourceBase, (nuint)(i + Vector128<float>.Count)));
                Vector128<ushort> packed = HalfTypeHelper.Pack(lower, upper);
                nuint destinationOffset = ((nuint)i / 4) * (uint)componentCount;
                Store16BitComponents(ComponentShuffle<WriteOrder<TPixel>>.Invoke(packed), ref destinationBase, destinationOffset, componentCount);
            }
        }

        // Use the same order for the last pixel and for the scalar fallback.
        for (int pixel = i / 4; pixel < source.Length; pixel++)
        {
            destination[pixel] = WriteHalf(Apply<TOperator>(source[pixel]));
        }
    }

    /// <inheritdoc/>
    protected internal override TPixel WithAlpha(Configuration configuration, TPixel source, float alpha)
        => IsAssociated
            ? base.WithAlpha(configuration, source, alpha)
            : ReplaceStoredAlpha(source, HalfTypeHelper.Pack(alpha));

    /// <inheritdoc/>
    protected override Vector4 Unpack(TPixel source) => ReadHalf(source);

    /// <inheritdoc/>
    protected override TPixel Pack(Vector4 source) => WriteHalf(source);
}
