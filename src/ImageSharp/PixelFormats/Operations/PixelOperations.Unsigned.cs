// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.PixelFormats.Operations.Shuffle;

namespace SixLabors.ImageSharp.PixelFormats.Operations;

/// <content>
/// Normalizes unsigned components and converts color values to the stored alpha representation.
/// </content>
internal static partial class PixelOperations
{
    /// <summary>
    /// Rounds the four lanes and copies only the leading words that the destination stores.
    /// </summary>
    /// <typeparam name="TPixel">The destination pixel format.</typeparam>
    /// <param name="value">The four bounded component values in word units.</param>
    /// <returns>The packed pixel in storage order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TPixel PackUnsignedWords<TPixel>(Vector4 value)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Apply the format shuffle before the typed store drops any unused components.
        ulong packed = Vector128.IsHardwareAccelerated
            ? SimdUtils.RoundToUInt16(value.AsVector128()).AsUInt64().ToScalar()
            : (ulong)MathF.Round(value.X) |
                ((ulong)MathF.Round(value.Y) << 16) |
                ((ulong)MathF.Round(value.Z) << 32) |
                ((ulong)MathF.Round(value.W) << 48);

        packed = ComponentShuffle<WriteOrder<TPixel>>.Invoke(packed);
        return StorePackedComponents<TPixel>(packed);
    }

    /// <summary>
    /// Applies <typeparamref name="TOperator"/> and writes the declared components as unsigned words in storage order.
    /// </summary>
    /// <typeparam name="TPixel">The destination format.</typeparam>
    /// <typeparam name="TOperator">The operation on each RGBA pixel before packing.</typeparam>
    /// <param name="source">The normalized input vectors.</param>
    /// <param name="destination">Storage for at least the source pixel count.</param>
    // A separate method gives the JIT an independent inlining budget for each operator.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void PackUnsignedWords<TPixel, TOperator>(ReadOnlySpan<Vector4> source, Span<TPixel> destination)
        where TPixel : unmanaged, IPixel<TPixel>
        where TOperator : struct, IRgbaOperator
    {
        ReadOnlySpan<float> components = MemoryMarshal.Cast<Vector4, float>(source);
        ref float input = ref MemoryMarshal.GetReference(components);
        ref ushort output = ref Unsafe.As<TPixel, ushort>(ref MemoryMarshal.GetReference(destination));
        int componentCount = WriteOrder<TPixel>.ComponentCount;

        // Each operation returns bounded word magnitudes. The store only rounds and shuffles.
        int i = 0;

        // Two registers of floats fill one register of words. This gives eight pixels at 512 bits, four at 256 or two at 128.
        // Each group starts and ends on a pixel boundary. The store keeps only the declared components.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = (components.Length - i).Vector512Count<float>() / 2;

            for (nuint block = 0; block < count; block++, i += Vector512<ushort>.Count)
            {
                Vector512<float> lower = TOperator.Apply(Vector512.LoadUnsafe(ref input, (uint)i));
                Vector512<float> upper = TOperator.Apply(Vector512.LoadUnsafe(ref input, (uint)(i + Vector512<float>.Count)));

                Vector512<ushort> packed = Vector512.Create(
                    SimdUtils.RoundToUInt16(lower),
                    SimdUtils.RoundToUInt16(upper));

                // i counts input float components. Convert to pixels, then to destination words without row padding.
                nuint offset = ((nuint)i / 4) * (uint)componentCount;
                Store16BitComponents(ComponentShuffle<WriteOrder<TPixel>>.Invoke(packed), ref output, offset, componentCount);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (components.Length - i).Vector256Count<float>() / 2;

            for (nuint block = 0; block < count; block++, i += Vector256<ushort>.Count)
            {
                Vector256<float> lower = TOperator.Apply(Vector256.LoadUnsafe(ref input, (uint)i));
                Vector256<float> upper = TOperator.Apply(Vector256.LoadUnsafe(ref input, (uint)(i + Vector256<float>.Count)));

                Vector256<ushort> packed = Vector256.Create(
                    SimdUtils.RoundToUInt16(lower),
                    SimdUtils.RoundToUInt16(upper));

                // i counts input float components. Convert to pixels, then to destination words without row padding.
                nuint offset = ((nuint)i / 4) * (uint)componentCount;
                Store16BitComponents(ComponentShuffle<WriteOrder<TPixel>>.Invoke(packed), ref output, offset, componentCount);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint count = (components.Length - i).Vector128Count<float>() / 2;

            for (nuint block = 0; block < count; block++, i += Vector128<ushort>.Count)
            {
                Vector128<float> lower = TOperator.Apply(Vector128.LoadUnsafe(ref input, (uint)i));
                Vector128<float> upper = TOperator.Apply(Vector128.LoadUnsafe(ref input, (uint)(i + Vector128<float>.Count)));

                Vector128<ushort> packed = Vector128.Create(
                    SimdUtils.RoundToUInt16(lower),
                    SimdUtils.RoundToUInt16(upper));

                // i counts input float components. Convert to pixels, then to destination words without row padding.
                nuint offset = ((nuint)i / 4) * (uint)componentCount;
                Store16BitComponents(ComponentShuffle<WriteOrder<TPixel>>.Invoke(packed), ref output, offset, componentCount);
            }
        }

        // Every vector loop ends on a pixel boundary. The final pixel applies the same operator before scalar packing.
        for (int pixel = i / 4; pixel < source.Length; pixel++)
        {
            destination[pixel] = PackUnsignedWords<TPixel>(Apply<TOperator>(source[pixel]));
        }
    }

    /// <summary>
    /// Bounds lanes for unsigned storage. Both signs of zero produce the same integer code.
    /// </summary>
    /// <remarks>
    /// On x86, a native maximum with NaN selects the second operand. Zero must be that
    /// operand. Other platforms use the ordered comparisons in <see cref="ColorNumerics"/>.
    /// </remarks>
    /// <param name="value">The components to pack.</param>
    /// <param name="maximum">The finite upper bound for each component.</param>
    /// <returns>Components from zero to the upper bound. NaN maps to zero.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> ClampToUnsigned(Vector128<float> value, Vector128<float> maximum)
        => Sse.IsSupported
            ? Vector128.MinNative(Vector128.MaxNative(value, Vector128<float>.Zero), maximum)
            : ColorNumerics.ClampToFinite(value, Vector128<float>.Zero, maximum);

    /// <inheritdoc cref="ClampToUnsigned(Vector128{float}, Vector128{float})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> ClampToUnsigned(Vector256<float> value, Vector256<float> maximum)
        => Avx.IsSupported
            ? Vector256.MinNative(Vector256.MaxNative(value, Vector256<float>.Zero), maximum)
            : ColorNumerics.ClampToFinite(value, Vector256<float>.Zero, maximum);

    /// <inheritdoc cref="ClampToUnsigned(Vector128{float}, Vector128{float})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> ClampToUnsigned(Vector512<float> value, Vector512<float> maximum)
        => Avx512F.IsSupported
            ? Vector512.MinNative(Vector512.MaxNative(value, Vector512<float>.Zero), maximum)
            : ColorNumerics.ClampToFinite(value, Vector512<float>.Zero, maximum);

    /// <summary>
    /// Recovers straight RGB before writing unsigned components.
    /// </summary>
    /// <remarks>
    /// A filter can produce negative components or alpha above one. Negative colors
    /// cannot contribute to unsigned output. Replace them and NaN with zero.
    /// Keep alpha above one until after division so the RGB values use the original scale.
    /// At zero alpha the division leaves RGB unchanged. A small positive alpha can cause
    /// overflow. The SDR curve and the unsigned writer each limit high inputs to one.
    /// This works because each color is stored separately. A luminance sum needs all three colors.
    /// </remarks>
    public readonly struct UnassociateUnormOperator : IRgbaOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 Apply(Vector4 source)
            => Numerics.UnPremultiply(ColorNumerics.ClampToFinite(source, Vector4.Zero, new Vector4(float.MaxValue)), 1F);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> source)
            => Numerics.UnPremultiply(ClampToUnsigned(source, Vector128.Create(float.MaxValue)));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> source)
            => Numerics.UnPremultiply(ClampToUnsigned(source, Vector256.Create(float.MaxValue)));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> source)
            => Numerics.UnPremultiply(ClampToUnsigned(source, Vector512.Create(float.MaxValue)));
    }

    /// <summary>
    /// Scales normalized components to unsigned codes. Keep fractional bits until the final store.
    /// Each lane is independent, so this operation also accepts a plane of luminance samples.
    /// </summary>
    /// <typeparam name="TComponent">The unsigned destination component.</typeparam>
    public readonly struct WriteUnassociatedUnormOperator<TComponent> : IRgbaOperator
        where TComponent : unmanaged, IUnsignedNumber<TComponent>, IMinMaxValue<TComponent>
    {
        /// <summary>
        /// Bounds one normalized component and scales it to the destination units.
        /// </summary>
        /// <param name="source">The input component.</param>
        /// <returns>The converted component.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Apply(float source) => ColorNumerics.ClampToFinite(source, 0F, 1F) * float.CreateTruncating(TComponent.MaxValue);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 Apply(Vector4 source)
            => ColorNumerics.ClampToFinite(source, Vector4.Zero, Vector4.One) * float.CreateTruncating(TComponent.MaxValue);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> source)
            => ClampToUnsigned(source, Vector128<float>.One) * float.CreateTruncating(TComponent.MaxValue);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> source)
            => ClampToUnsigned(source, Vector256<float>.One) * float.CreateTruncating(TComponent.MaxValue);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> source)
            => ClampToUnsigned(source, Vector512<float>.One) * float.CreateTruncating(TComponent.MaxValue);
    }

    /// <summary>
    /// Normalizes unsigned byte or word codes. Each input lane contains one exact integer.
    /// </summary>
    /// <typeparam name="TComponent">The stored unsigned component.</typeparam>
    public readonly struct NormalizeOperator<TComponent> : IRgbaOperator
        where TComponent : unmanaged, IUnsignedNumber<TComponent>, IMinMaxValue<TComponent>
    {
        /// <summary>
        /// Gets the reciprocal rounded to float.
        /// </summary>
        private static float High
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Unsafe.SizeOf<TComponent>() == 1 ? Numerics.ByteReciprocalHigh : Numerics.UInt16ReciprocalHigh;
        }

        /// <summary>
        /// Gets the low part of the reciprocal. Adding both products gives the same float as division by the maximum.
        /// </summary>
        private static float Low
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Unsafe.SizeOf<TComponent>() == 1 ? Numerics.ByteReciprocalLow : Numerics.UInt16ReciprocalLow;
        }

        /// <summary>
        /// Normalizes a single unsigned code. A component plane can end before a full RGBA group.
        /// </summary>
        /// <param name="source">The input component.</param>
        /// <returns>The converted component.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Apply(float source) => source / float.CreateTruncating(TComponent.MaxValue);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 Apply(Vector4 source) => source / float.CreateTruncating(TComponent.MaxValue);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> source)
            => Vector128_.DivideByReciprocalParts(
                source,
                Vector128.Create(float.CreateTruncating(TComponent.MaxValue)),
                Vector128.Create(High),
                Vector128.Create(Low));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> source)
            => Vector256_.DivideByReciprocalParts(
                source,
                Vector256.Create(float.CreateTruncating(TComponent.MaxValue)),
                Vector256.Create(High),
                Vector256.Create(Low));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> source)
            => Vector512_.DivideByReciprocalParts(source, Vector512.Create(High), Vector512.Create(Low));
    }

    /// <summary>
    /// Divides RGB by the original alpha code and normalizes alpha by the component maximum.
    /// At zero alpha, normalize all four codes to preserve the stored colors.
    /// Only a word code divided by a small alpha can exceed the upper RGB limit.
    /// Alpha is already in range. The same upper limit can safely apply to all four lanes.
    /// </summary>
    /// <typeparam name="TComponent">The stored unsigned component.</typeparam>
    public readonly struct ReadAssociatedUnormOperator<TComponent> : IRgbaOperator
        where TComponent : unmanaged, IUnsignedNumber<TComponent>, IMinMaxValue<TComponent>
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 Apply(Vector4 source)
        {
            Vector4 value = Numerics.UnPremultiply(source, float.CreateTruncating(TComponent.MaxValue));
            return Unsafe.SizeOf<TComponent>() == sizeof(byte)
                ? value
                : Vector4.Min(value, new Vector4(ColorNumerics.MaxColorValue));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> source)
        {
            Vector128<float> value = Numerics.UnPremultiply(source, float.CreateTruncating(TComponent.MaxValue));
            return Unsafe.SizeOf<TComponent>() == sizeof(byte)
                ? value
                : Vector128.Min(value, Vector128.Create(ColorNumerics.MaxColorValue));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> source)
        {
            Vector256<float> value = Numerics.UnPremultiply(source, float.CreateTruncating(TComponent.MaxValue));
            return Unsafe.SizeOf<TComponent>() == sizeof(byte)
                ? value
                : Vector256.Min(value, Vector256.Create(ColorNumerics.MaxColorValue));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> source)
        {
            Vector512<float> value = Numerics.UnPremultiply(source, float.CreateTruncating(TComponent.MaxValue));
            return Unsafe.SizeOf<TComponent>() == sizeof(byte)
                ? value
                : Vector512.Min(value, Vector512.Create(ColorNumerics.MaxColorValue));
        }
    }

    /// <summary>
    /// Converts straight normalized RGBA to associated values in the units of <typeparamref name="TComponent"/>.
    /// </summary>
    /// <remarks>
    /// The input range is [0, 1]. NaN maps to zero. The maximum is 255 for bytes and 65535 for words.
    /// The product of alpha and the maximum rounds to the nearest integer with ties to even.
    /// Multiplication by this stored alpha code gives associated RGB in destination units.
    /// </remarks>
    /// <typeparam name="TComponent">The unsigned storage type, either <see cref="byte"/> or <see cref="ushort"/>.</typeparam>
    public readonly struct WriteAssociatedUnormOperator<TComponent> : IRgbaOperator
        where TComponent : unmanaged, IUnsignedNumber<TComponent>, IMinMaxValue<TComponent>
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 Apply(Vector4 source)
        {
            // Round alpha first. Each stored color must use the alpha that the pixel can represent.
            source = ColorNumerics.ClampToFinite(source, Vector4.Zero, Vector4.One);
            float alpha = MathF.Round(source.W * float.CreateTruncating(TComponent.MaxValue));
            return new Vector4(source.X * alpha, source.Y * alpha, source.Z * alpha, alpha);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> source)
        {
            source = ClampToUnsigned(source, Vector128<float>.One);
            Vector128<float> alpha = Vector128_.ShuffleNative(source, 0b_11_11_11_11);
            Vector128<float> storedAlpha = Vector128.Round(alpha * Vector128.Create(float.CreateTruncating(TComponent.MaxValue)));

            // RGB is associated with the quantized alpha. The alpha lane stores that value.
            return Numerics.WithW(source * storedAlpha, storedAlpha);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> source)
        {
            source = ClampToUnsigned(source, Vector256<float>.One);
            Vector256<float> alpha = Vector256_.ShuffleNative(source, 0b_11_11_11_11);
            Vector256<float> storedAlpha = Vector256.Round(alpha * Vector256.Create(float.CreateTruncating(TComponent.MaxValue)));

            // Each four-lane group uses its own stored alpha, as in the 128-bit form.
            return Numerics.WithW(source * storedAlpha, storedAlpha);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> source)
        {
            source = ClampToUnsigned(source, Vector512<float>.One);
            Vector512<float> alpha = Vector512_.ShuffleNative(source, 0b_11_11_11_11);
            Vector512<float> storedAlpha = Vector512.Round(alpha * Vector512.Create(float.CreateTruncating(TComponent.MaxValue)));

            // Each four-lane group uses its own stored alpha, as in the 128-bit form.
            return Numerics.WithW(source * storedAlpha, storedAlpha);
        }
    }

    /// <summary>
    /// Converts associated normalized RGBA to the units of <typeparamref name="TComponent"/>. RGB must match the opacity that the destination stores.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The maximum is 255 for bytes and 65535 for words. The alpha code sets the upper limit for every channel.
    /// If the code is zero, all colors become zero. NaN and negative alpha map to zero. Positive infinity maps to the maximum.
    /// </para>
    /// <para>
    /// If scaled alpha equals the stored code, direct multiplication by the maximum preserves exact RGB midpoints.
    /// Otherwise, division by the original alpha restores straight RGB. Multiplication by the stored code restores association.
    /// The fourth lane uses the same calculation. For positive finite alpha, division by itself gives one.
    /// </para>
    /// </remarks>
    /// <typeparam name="TComponent">The unsigned storage type, either <see cref="byte"/> or <see cref="ushort"/>.</typeparam>
    public readonly struct RescaleAssociatedUnormOperator<TComponent> : IRgbaOperator
        where TComponent : unmanaged, IUnsignedNumber<TComponent>, IMinMaxValue<TComponent>
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 Apply(Vector4 source)
        {
            float alpha = ColorNumerics.ClampToFinite(source.W, 0F, float.MaxValue);
            float maximum = float.CreateTruncating(TComponent.MaxValue);
            float scaled = alpha * maximum;
            float stored = MathF.Round(MathF.Min(scaled, maximum));
            if (stored == 0F)
            {
                return Vector4.Zero;
            }

            // A change in alpha requires a new association. Keep the original RGB precision otherwise.
            Vector4 result = scaled == stored ? source * maximum : (source / alpha) * stored;
            return ColorNumerics.ClampToFinite(result, Vector4.Zero, new Vector4(stored));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> source)
        {
            Vector128<float> maximum = Vector128.Create(float.CreateTruncating(TComponent.MaxValue));

            // Keep positive finite alpha for the RGB division. Infinity becomes float.MaxValue.
            Vector128<float> alpha = Vector128_.ShuffleNative(source, 0b_11_11_11_11);
            alpha = ClampToUnsigned(alpha, Vector128.Create(float.MaxValue));
            Vector128<float> scaledAlpha = alpha * maximum;
            Vector128<float> storedAlpha = Vector128.Round(Vector128.MinNative(scaledAlpha, maximum));
            Vector128<float> result = (source / alpha) * storedAlpha;

            result = Vector128.ConditionalSelect(Vector128.Equals(scaledAlpha, storedAlpha), source * maximum, result);
            return ClampToUnsigned(result, storedAlpha);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> source)
        {
            Vector256<float> maximum = Vector256.Create(float.CreateTruncating(TComponent.MaxValue));

            // Each four-lane group uses its own alpha, with the same rules as the 128-bit form.
            Vector256<float> alpha = Vector256_.ShuffleNative(source, 0b_11_11_11_11);
            alpha = ClampToUnsigned(alpha, Vector256.Create(float.MaxValue));
            Vector256<float> scaledAlpha = alpha * maximum;
            Vector256<float> storedAlpha = Vector256.Round(Vector256.MinNative(scaledAlpha, maximum));
            Vector256<float> result = (source / alpha) * storedAlpha;

            result = Vector256.ConditionalSelect(Vector256.Equals(scaledAlpha, storedAlpha), source * maximum, result);
            return ClampToUnsigned(result, storedAlpha);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> source)
        {
            Vector512<float> maximum = Vector512.Create(float.CreateTruncating(TComponent.MaxValue));

            // Each four-lane group uses its own alpha, with the same rules as the 128-bit form.
            Vector512<float> alpha = Vector512_.ShuffleNative(source, 0b_11_11_11_11);
            alpha = ClampToUnsigned(alpha, Vector512.Create(float.MaxValue));
            Vector512<float> scaledAlpha = alpha * maximum;
            Vector512<float> storedAlpha = Vector512.Round(Vector512.MinNative(scaledAlpha, maximum));
            Vector512<float> result = (source / alpha) * storedAlpha;

            result = Vector512.ConditionalSelect(Vector512.Equals(scaledAlpha, storedAlpha), source * maximum, result);
            return ClampToUnsigned(result, storedAlpha);
        }
    }
}
