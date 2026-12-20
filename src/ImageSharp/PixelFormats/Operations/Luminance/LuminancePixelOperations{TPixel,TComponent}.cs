// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles.Companding;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.PixelFormats.Operations.Converters;
using SixLabors.ImageSharp.PixelFormats.Operations.Shuffle;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Luminance;

/// <summary>
/// Converts unsigned 8-bit or 16-bit luminance with optional straight alpha of the same precision.
/// </summary>
/// <remarks>
/// Declare luminance and optional alpha in storage order in <see cref="PixelComponentInfo"/>. Either component can come first.
/// For a pixel with alpha, specify <see cref="PixelAlphaRepresentation.Unassociated"/>. Otherwise, specify <see cref="PixelAlphaRepresentation.None"/>.
/// </remarks>
/// <typeparam name="TPixel">The luminance pixel format.</typeparam>
/// <typeparam name="TComponent">The byte or word that stores each component.</typeparam>
public abstract class LuminancePixelOperations<TPixel, TComponent>
    : UnsignedPixelOperations<TPixel>, IPackedPixelReader<TPixel, uint>, IPackedPixelReader<TPixel, ulong>
    where TPixel : unmanaged, IPixel<TPixel>
    where TComponent : unmanaged, IBinaryInteger<TComponent>, IUnsignedNumber<TComponent>, IMinMaxValue<TComponent>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LuminancePixelOperations{TPixel, TComponent}"/> class.
    /// </summary>
    /// <exception cref="InvalidOperationException">The component count or pixel size does not match the luminance and alpha fields.</exception>
    private protected LuminancePixelOperations()
    {
        // The row reader advances by Channels. This must match the number of values it reads per pixel.
        int stride = HasAlpha ? 2 : 1;
        if (Channels != stride || Unsafe.SizeOf<TPixel>() != stride * Unsafe.SizeOf<TComponent>())
        {
            throw new InvalidOperationException("The component count and pixel size must match the luminance and alpha fields.");
        }
    }

    /// <summary>
    /// Gets a value indicating whether the pixel stores alpha.
    /// </summary>
    internal static bool HasAlpha => PixelInfo.AlphaRepresentation != PixelAlphaRepresentation.None;

    /// <summary>
    /// Exchanges the two components when alpha comes first. The same exchange works on reads and writes.
    /// </summary>
    /// <typeparam name="T">A single component or a register of components.</typeparam>
    /// <param name="first">The first component or plane.</param>
    /// <param name="second">The second component or plane.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void OrderPair<T>(ref T first, ref T second)
        where T : unmanaged
    {
        if (ReadOrder<TPixel>.AlphaIndex == 0)
        {
            RuntimeUtility.Swap(ref first, ref second);
        }
    }

    /// <summary>
    /// Stores one pixel in the declared component order.
    /// </summary>
    /// <param name="luminance">The rounded luminance code.</param>
    /// <param name="alpha">The alpha code. A single-channel pixel omits it.</param>
    /// <returns>The stored pixel.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static TPixel CreatePixel(TComponent luminance, TComponent alpha)
    {
        TPixel pixel = default;
        ref TComponent first = ref Unsafe.As<TPixel, TComponent>(ref pixel);
        if (HasAlpha)
        {
            OrderPair(ref luminance, ref alpha);
            Unsafe.Add(ref first, 1) = alpha;
        }

        first = luminance;
        return pixel;
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    uint IPackedPixelReader<TPixel, uint>.ReadPacked(TPixel source) => (uint)Reader<byte>.Invoke(source);

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    ulong IPackedPixelReader<TPixel, ulong>.ReadPacked(TPixel source) => Reader<ushort>.Invoke(source);

    /// <inheritdoc/>
    internal override void CopyTo<TDestination>(ReadOnlySpan<TPixel> source, Span<TDestination> destination, UnsignedPixelOperations<TDestination> writer)
    {
        // Opaque luminance needs no multiplication. 32-bit luminance and associated alpha outputs use the wide path below.
        if (Unsafe.SizeOf<TComponent>() == sizeof(uint) || (HasAlpha && PixelOperations<TDestination>.IsAssociated))
        {
            base.CopyTo(source, destination, writer);
            return;
        }

        // Replicate luminance in all three color lanes as the kernel reads each pixel.
        if (writer.Encoding == ComponentEncoding.Unorm8)
        {
            PixelConverter.ByteWriter<TPixel, Reader<byte>>.Store<ComponentShuffle<WriteOrder<TDestination>>, TDestination>(source, destination);
            return;
        }

        if (writer.Encoding == ComponentEncoding.Unorm16)
        {
            PixelConverter.UInt16Writer<TPixel, Reader<ushort>>.Store<ComponentShuffle<WriteOrder<TDestination>>, TDestination>(source, destination);
            return;
        }

        base.CopyTo(source, destination, writer);
    }

    /// <inheritdoc/>
    internal override InlineArray4<uint> Read(TPixel source)
        => PixelConverter.ScaleUnormTo32<TComponent>(Reader<TComponent>.Invoke(source));

    /// <inheritdoc/>
    /// <remarks>
    /// Normalize an opaque intensity once. When the pixel has alpha, normalize all four lanes together.
    /// </remarks>
    protected override Vector4 Unpack(TPixel source)
    {
        if (HasAlpha)
        {
            return SimdUtils.UnpackUnsigned<TComponent, NormalizeOperator<TComponent>>(Reader<TComponent>.Invoke(source));
        }

        // Normalize the single stored code before broadcasting it to the three color lanes.
        float intensity = NormalizeOperator<TComponent>.Apply(float.CreateTruncating(Unsafe.BitCast<TPixel, TComponent>(source)));
        return new Vector4(intensity, intensity, intensity, 1F);
    }

    /// <inheritdoc />
    protected internal override void ToVector4Core(
        Configuration configuration,
        ReadOnlySpan<TPixel> source,
        Span<Vector4> destination,
        PixelVectorRepresentation representation,
        bool compand)
    {
        // Expand luminance once before copying it to R, G and B. Alpha stays linear.
        bool associate = HasAlpha && (representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized);
        if (compand)
        {
            this.ReadRow<SRgbCompanding.SdrCurve>(source, destination, associate);
        }
        else
        {
            this.ReadRow<CompandingUtilities.IdentityCurve>(source, destination, associate);
        }
    }

    /// <inheritdoc />
    protected internal override void FromVector4Core(
        Configuration configuration,
        ReadOnlySpan<Vector4> source,
        Span<TPixel> destination,
        PixelVectorRepresentation representation,
        bool compand)
        => this.WriteRow<WriteUnassociatedUnormOperator<TComponent>>(source, destination, representation, compand);

    /// <summary>
    /// Selects the conversion to straight RGB before the final luminance packing operation.
    /// </summary>
    /// <typeparam name="TOutput">The operation on straight RGB before packing.</typeparam>
    /// <param name="source">The working vectors.</param>
    /// <param name="destination">The stored pixels.</param>
    /// <param name="representation">The input representation.</param>
    /// <param name="compand">Whether to compress RGB.</param>
    private protected void WriteRow<TOutput>(ReadOnlySpan<Vector4> source, Span<TPixel> destination, PixelVectorRepresentation representation, bool compand)
        where TOutput : struct, IRgbaOperator
    {
        // Recover straight RGB before compression. The luminance weights apply to the encoded RGB values.
        if (representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized)
        {
            if (compand)
            {
                this.Pack<WriteOperator<UnassociatedAlphaOperator, SRgbCompanding.SdrCurve, TOutput>>(
                    source,
                    destination);
            }
            else
            {
                this.Pack<WriteOperator<UnassociatedAlphaOperator, CompandingUtilities.IdentityCurve, TOutput>>(
                    source,
                    destination);
            }
        }
        else if (compand)
        {
            this.Pack<WriteOperator<IdentityOperator, SRgbCompanding.SdrCurve, TOutput>>(
                source,
                destination);
        }
        else
        {
            this.Pack<TOutput>(source, destination);
        }
    }

    /// <summary>
    /// Expands each intensity once and supplies opaque alpha.
    /// </summary>
    /// <typeparam name="TCurve">The transfer curve for luminance.</typeparam>
    /// <param name="source">The stored pixels.</param>
    /// <param name="destination">One vector per pixel.</param>
    private protected abstract void Unpack<TCurve>(ReadOnlySpan<TPixel> source, Span<Vector4> destination)
        where TCurve : CompandingUtilities.ICompandingCurve;

    /// <summary>
    /// Expands each intensity and applies the alpha operation to the resulting RGB values.
    /// </summary>
    /// <typeparam name="TCurve">The transfer curve for luminance.</typeparam>
    /// <typeparam name="TAlpha">The operation that supplies the requested alpha representation.</typeparam>
    /// <param name="source">The stored pairs.</param>
    /// <param name="destination">One vector per pair.</param>
    private protected abstract void Unpack<TCurve, TAlpha>(ReadOnlySpan<TPixel> source, Span<Vector4> destination)
        where TCurve : CompandingUtilities.ICompandingCurve
        where TAlpha : struct, IRgbaOperator;

    /// <summary>
    /// Converts straight RGB in storage units to luminance and stores any alpha.
    /// </summary>
    /// <typeparam name="TOperator">The operation that supplies straight RGB in storage units.</typeparam>
    /// <param name="source">The input vectors.</param>
    /// <param name="destination">One stored pixel per vector.</param>
    private protected abstract void Pack<TOperator>(ReadOnlySpan<Vector4> source, Span<TPixel> destination)
        where TOperator : struct, IRgbaOperator;

    /// <summary>
    /// Selects the row reader for opaque or stored alpha.
    /// </summary>
    /// <typeparam name="TCurve">The transfer curve for luminance.</typeparam>
    /// <param name="source">The stored pixels.</param>
    /// <param name="destination">One RGBA vector for each pixel.</param>
    /// <param name="associate">Whether to multiply RGB by alpha after expansion.</param>
    private void ReadRow<TCurve>(ReadOnlySpan<TPixel> source, Span<Vector4> destination, bool associate)
        where TCurve : CompandingUtilities.ICompandingCurve
    {
        if (!HasAlpha)
        {
            this.Unpack<TCurve>(source, destination);
        }
        else if (associate)
        {
            this.Unpack<TCurve, AssociatedAlphaOperator>(source, destination);
        }
        else
        {
            this.Unpack<TCurve, IdentityOperator>(source, destination);
        }
    }

    /// <summary>
    /// Copies luminance to the three color lanes and supplies stored or opaque alpha.
    /// </summary>
    /// <typeparam name="TOutput">The byte or word consumed by the destination shuffle.</typeparam>
    private protected readonly struct Reader<TOutput> : PixelConverter.IComponentSource<TPixel, TOutput>
        where TOutput : unmanaged
    {
        /// <summary>
        /// Gets the indices that repeat luminance in each four-component group.
        /// </summary>
        private static Vector128<byte> Mask
        {
            get
            {
                // Pad2 puts L and A in the first two slots of each group. The mask selects L, L, L and A.
                // For AL, XOR each index with 1 for bytes or 2 for words. This swaps the slots and preserves byte order.
                if (Unsafe.SizeOf<TOutput>() == sizeof(byte))
                {
                    Vector128<byte> bytes = Vector128.Create((byte)0, 0, 0, 1, 4, 4, 4, 5, 8, 8, 8, 9, 12, 12, 12, 13);
                    return HasAlpha && ReadOrder<TPixel>.AlphaIndex == 0 ? bytes ^ Vector128.Create((byte)1) : bytes;
                }

                Vector128<byte> words = Vector128.Create((byte)0, 1, 0, 1, 0, 1, 2, 3, 8, 9, 8, 9, 8, 9, 10, 11);
                return HasAlpha && ReadOrder<TPixel>.AlphaIndex == 0 ? words ^ Vector128.Create((byte)2) : words;
            }
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ulong Invoke(TPixel source)
        {
            uint intensity;
            uint alpha;
            if (HasAlpha)
            {
                // Only a pair has a second field. Read both fields in their declared order.
                InlineArray2<TComponent> pair = Unsafe.BitCast<TPixel, InlineArray2<TComponent>>(source);
                intensity = uint.CreateTruncating(pair[0]);
                alpha = uint.CreateTruncating(pair[1]);
                OrderPair(ref intensity, ref alpha);
            }
            else
            {
                // A single component occupies the whole pixel. Read its value directly.
                intensity = uint.CreateTruncating(Unsafe.BitCast<TPixel, TComponent>(source));
                alpha = uint.CreateTruncating(TComponent.MaxValue);
            }

            if (Unsafe.SizeOf<TOutput>() == sizeof(byte))
            {
                if (Unsafe.SizeOf<TComponent>() == sizeof(ushort))
                {
                    intensity = ColorNumerics.From16BitTo8Bit((ushort)intensity);
                    alpha = ColorNumerics.From16BitTo8Bit((ushort)alpha);
                }
                else if (Unsafe.SizeOf<TComponent>() == sizeof(uint))
                {
                    intensity = ColorNumerics.From32BitTo8Bit(intensity);
                    alpha = ColorNumerics.From32BitTo8Bit(alpha);
                }

                // Repeat one byte in the low three bytes. The high byte holds alpha.
                return (intensity * 0x010101U) | (alpha << 24);
            }

            if (Unsafe.SizeOf<TComponent>() == sizeof(byte))
            {
                intensity = ColorNumerics.From8BitTo16Bit((byte)intensity);
                alpha = ColorNumerics.From8BitTo16Bit((byte)alpha);
            }
            else if (Unsafe.SizeOf<TComponent>() == sizeof(uint))
            {
                intensity = ColorNumerics.From32BitTo16Bit(intensity);
                alpha = ColorNumerics.From32BitTo16Bit(alpha);
            }

            // Repeat one word in the low three words. The high word holds alpha.
            return (intensity * 0x000100010001UL) | ((ulong)alpha << 48);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref TPixel row,
            nuint x,
            out Vector512<TOutput> pixels0,
            out Vector512<TOutput> pixels1,
            out Vector512<TOutput> pixels2,
            out Vector512<TOutput> pixels3)
        {
            ref TComponent source = ref Unsafe.As<TPixel, TComponent>(ref row);
            nuint start = x * (uint)Channels;
            nuint step = (uint)Vector512<TOutput>.Count;
            PixelConverter.LoadComponents(ref source, start, out Vector512<TOutput> first);

            // A second register supplies the other half of a paired group. For L alone,
            // widen the two halves to leave space for the missing alpha component.
            Vector512<byte> lower;
            Vector512<byte> upper;
            if (HasAlpha)
            {
                PixelConverter.LoadComponents(ref source, start + step, out Vector512<TOutput> second);
                lower = first.AsByte();
                upper = second.AsByte();
            }
            else if (Unsafe.SizeOf<TOutput>() == sizeof(byte))
            {
                lower = Vector512.WidenLower(first.AsByte()).AsByte();
                upper = Vector512.WidenUpper(first.AsByte()).AsByte();
            }
            else
            {
                lower = Vector512.WidenLower(first.AsUInt16()).AsByte();
                upper = Vector512.WidenUpper(first.AsUInt16()).AsByte();
            }

            // Repeat luminance in RGB. The fourth lane takes stored alpha or all bits set.
            SimdUtils.Pad2(lower.As<byte, TOutput>(), out Vector512<byte> padded0, out Vector512<byte> padded1);
            SimdUtils.Pad2(upper.As<byte, TOutput>(), out Vector512<byte> padded2, out Vector512<byte> padded3);
            Vector128<byte> mask = Mask;
            Vector512<byte> opaque = Unsafe.SizeOf<TOutput>() == sizeof(byte)
                ? Vector512.Create(HasAlpha ? 0U : 0xFF000000U).AsByte()
                : Vector512.Create(HasAlpha ? 0UL : 0xFFFF000000000000UL).AsByte();

            pixels0 = (Vector512_.ShufflePerLane(padded0, mask) | opaque).As<byte, TOutput>();
            pixels1 = (Vector512_.ShufflePerLane(padded1, mask) | opaque).As<byte, TOutput>();
            pixels2 = (Vector512_.ShufflePerLane(padded2, mask) | opaque).As<byte, TOutput>();
            pixels3 = (Vector512_.ShufflePerLane(padded3, mask) | opaque).As<byte, TOutput>();
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref TPixel row,
            nuint x,
            out Vector256<TOutput> pixels0,
            out Vector256<TOutput> pixels1,
            out Vector256<TOutput> pixels2,
            out Vector256<TOutput> pixels3)
        {
            ref TComponent source = ref Unsafe.As<TPixel, TComponent>(ref row);
            nuint start = x * (uint)Channels;
            nuint step = (uint)Vector256<TOutput>.Count;
            PixelConverter.LoadComponents(ref source, start, out Vector256<TOutput> first);

            // A second register supplies the other half of a paired group. For L alone,
            // widen the two halves to leave space for the missing alpha component.
            Vector256<byte> lower;
            Vector256<byte> upper;
            if (HasAlpha)
            {
                PixelConverter.LoadComponents(ref source, start + step, out Vector256<TOutput> second);
                lower = first.AsByte();
                upper = second.AsByte();
            }
            else if (Unsafe.SizeOf<TOutput>() == sizeof(byte))
            {
                lower = Vector256.WidenLower(first.AsByte()).AsByte();
                upper = Vector256.WidenUpper(first.AsByte()).AsByte();
            }
            else
            {
                lower = Vector256.WidenLower(first.AsUInt16()).AsByte();
                upper = Vector256.WidenUpper(first.AsUInt16()).AsByte();
            }

            // Repeat luminance in RGB. The fourth lane takes stored alpha or all bits set.
            SimdUtils.Pad2(lower.As<byte, TOutput>(), out Vector256<byte> padded0, out Vector256<byte> padded1);
            SimdUtils.Pad2(upper.As<byte, TOutput>(), out Vector256<byte> padded2, out Vector256<byte> padded3);
            Vector128<byte> mask = Mask;
            Vector256<byte> opaque = Unsafe.SizeOf<TOutput>() == sizeof(byte)
                ? Vector256.Create(HasAlpha ? 0U : 0xFF000000U).AsByte()
                : Vector256.Create(HasAlpha ? 0UL : 0xFFFF000000000000UL).AsByte();

            pixels0 = (Vector256_.ShufflePerLane(padded0, mask) | opaque).As<byte, TOutput>();
            pixels1 = (Vector256_.ShufflePerLane(padded1, mask) | opaque).As<byte, TOutput>();
            pixels2 = (Vector256_.ShufflePerLane(padded2, mask) | opaque).As<byte, TOutput>();
            pixels3 = (Vector256_.ShufflePerLane(padded3, mask) | opaque).As<byte, TOutput>();
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref TPixel row,
            nuint x,
            out Vector128<TOutput> pixels0,
            out Vector128<TOutput> pixels1,
            out Vector128<TOutput> pixels2,
            out Vector128<TOutput> pixels3)
        {
            ref TComponent source = ref Unsafe.As<TPixel, TComponent>(ref row);
            nuint start = x * (uint)Channels;
            nuint step = (uint)Vector128<TOutput>.Count;
            PixelConverter.LoadComponents(ref source, start, out Vector128<TOutput> first);

            // A second register supplies the other half of a paired group. For L alone,
            // widen the two halves to leave space for the missing alpha component.
            Vector128<byte> lower;
            Vector128<byte> upper;
            if (HasAlpha)
            {
                PixelConverter.LoadComponents(ref source, start + step, out Vector128<TOutput> second);
                lower = first.AsByte();
                upper = second.AsByte();
            }
            else if (Unsafe.SizeOf<TOutput>() == sizeof(byte))
            {
                lower = Vector128.WidenLower(first.AsByte()).AsByte();
                upper = Vector128.WidenUpper(first.AsByte()).AsByte();
            }
            else
            {
                lower = Vector128.WidenLower(first.AsUInt16()).AsByte();
                upper = Vector128.WidenUpper(first.AsUInt16()).AsByte();
            }

            // Repeat luminance in RGB. The fourth lane takes stored alpha or all bits set.
            SimdUtils.Pad2(lower.As<byte, TOutput>(), out Vector128<byte> padded0, out Vector128<byte> padded1);
            SimdUtils.Pad2(upper.As<byte, TOutput>(), out Vector128<byte> padded2, out Vector128<byte> padded3);
            Vector128<byte> mask = Mask;
            Vector128<byte> opaque = Unsafe.SizeOf<TOutput>() == sizeof(byte)
                ? Vector128.Create(HasAlpha ? 0U : 0xFF000000U).AsByte()
                : Vector128.Create(HasAlpha ? 0UL : 0xFFFF000000000000UL).AsByte();

            pixels0 = (Vector128.ShuffleNative(padded0, mask) | opaque).As<byte, TOutput>();
            pixels1 = (Vector128.ShuffleNative(padded1, mask) | opaque).As<byte, TOutput>();
            pixels2 = (Vector128.ShuffleNative(padded2, mask) | opaque).As<byte, TOutput>();
            pixels3 = (Vector128.ShuffleNative(padded3, mask) | opaque).As<byte, TOutput>();
        }
    }
}
