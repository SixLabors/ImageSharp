// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles.Companding;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.PixelFormats.Operations.Converters;
using SixLabors.ImageSharp.PixelFormats.Operations.Shuffle;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

/// <summary>
/// Converts pixels that store one to four unsigned 16-bit components in any component order.
/// </summary>
/// <remarks>
/// Declare the components in storage order in <see cref="PixelComponentInfo"/>. Store them consecutively without padding.
/// Missing colors read as zero. Missing alpha reads as one.
/// If the pixel stores straight alpha, specify <see cref="PixelAlphaRepresentation.Unassociated"/>.
/// If the pixel omits alpha, specify <see cref="PixelAlphaRepresentation.None"/>.
/// For colors multiplied by alpha, use <see cref="AssociatedUInt16PixelOperations{TPixel}"/>.
/// </remarks>
/// <typeparam name="TPixel">The pixel format with straight colors and optional alpha.</typeparam>
public class UInt16PixelOperations<TPixel>
    : UnsignedPixelOperations<TPixel, ushort>, IPackedPixelReader<TPixel, uint>, IPackedPixelReader<TPixel, ulong>, IPackedPixelWriter<TPixel, ulong>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <inheritdoc/>
    internal sealed override ComponentEncoding Encoding => ComponentEncoding.Unorm16;

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    ulong IPackedPixelReader<TPixel, ulong>.ReadPacked(TPixel source) => ReadStoredWords(source);

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    uint IPackedPixelReader<TPixel, uint>.ReadPacked(TPixel source)
        => ComponentShuffle<ReadOrder<TPixel>>.Invoke((uint)PixelConverter.UInt16Reader<TPixel, TPixel, byte>.Invoke(source));

    /// <inheritdoc/>
    internal override void CopyTo<TDestination>(ReadOnlySpan<TPixel> source, Span<TDestination> destination, UnsignedPixelOperations<TDestination> writer)
    {
        if (writer.RequiresAlphaConversion(IsAssociated, this.RgbDenominator))
        {
            base.CopyTo(source, destination, writer);
            return;
        }

        if (writer.Encoding == ComponentEncoding.Unorm8)
        {
            PixelConverter.ByteWriter<TPixel, PixelConverter.UInt16Reader<TPixel, TPixel, byte>>
                .Store<ComponentShuffle<ConversionOrder<TPixel, TDestination>>, TDestination>(source, destination);

            return;
        }

        base.CopyTo(source, destination, writer);
    }

    /// <inheritdoc/>
    internal override InlineArray4<uint> Read(TPixel source)
        => PixelConverter.ScaleUnormTo32<ushort>(ReadStoredWords(source));

    /// <inheritdoc/>
    internal override void Read(ReadOnlySpan<TPixel> source, Span<InlineArray4<uint>> destination)
    {
        ReadOnlySpan<ushort> row = MemoryMarshal.Cast<TPixel, ushort>(source);
        Span<uint> codes = MemoryMarshal.Cast<InlineArray4<uint>, uint>(destination);
        if (Channels != 4 || !ComponentShuffle<ReadOrder<TPixel>>.IsIdentity)
        {
            // Fill the second half first. Widening then consumes each group of words
            // before the larger output reaches it.
            Span<ushort> rgba = MemoryMarshal.Cast<InlineArray4<uint>, ushort>(destination)[^(source.Length * 4)..];
            PixelConverter.UInt16Writer<TPixel, PixelConverter.UInt16Reader<TPixel, TPixel, ushort>>
                .Store<ComponentShuffle<ReadOrder<TPixel>>, Vector64<ushort>>(
                    source,
                    MemoryMarshal.Cast<ushort, Vector64<ushort>>(rgba));

            row = rgba;
        }

        PixelConverter.ScaleUnorm16To32(row, codes);
    }

    /// <inheritdoc/>
    internal override TPixel Write(InlineArray4<uint> source, bool associated, uint rgbDenominator)
        => WritePacked(this.PackCodes(source, associated, rgbDenominator));

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    TPixel IPackedPixelWriter<TPixel, ulong>.WritePacked(ulong source) => WritePacked(source);

    /// <summary>
    /// Places the RGBA components in storage order and keeps only the components in the pixel.
    /// </summary>
    /// <param name="source">Four packed components in RGBA order.</param>
    /// <returns>The stored pixel.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TPixel WritePacked(ulong source)
    {
        ulong packed = ComponentShuffle<WriteOrder<TPixel>>.Invoke(source);
        return StorePackedComponents<TPixel>(packed);
    }

    /// <inheritdoc/>
    internal override void Write(Span<InlineArray4<uint>> source, Span<TPixel> destination, bool associated, uint rgbDenominator)
    {
        bool direct = Channels == 4 && ComponentShuffle<WriteOrder<TPixel>>.IsIdentity;
        Span<ushort> rgba = direct
            ? MemoryMarshal.Cast<TPixel, ushort>(destination)
            : MemoryMarshal.Cast<InlineArray4<uint>, ushort>(source)[..(source.Length * 4)];

        if (this.RequiresAlphaConversion(associated, rgbDenominator))
        {
            PixelConverter.ScalePixels(source, rgba, associated, IsAssociated);
        }
        else
        {
            PixelConverter.ScaleUnorm32To16(MemoryMarshal.Cast<InlineArray4<uint>, uint>(source), rgba);
        }

        if (!direct)
        {
            // The intermediate row has four words per pixel before the shuffle and slice.
            ReadOnlySpan<Vector64<ushort>> pixels = MemoryMarshal.Cast<ushort, Vector64<ushort>>(rgba);
            PixelConverter.UInt16Writer<Vector64<ushort>, PixelConverter.UInt16Reader<TPixel, Vector64<ushort>, ushort>>
                .Store<ComponentShuffle<WriteOrder<TPixel>>, TPixel>(pixels, destination);
        }
    }

    /// <inheritdoc/>
    protected override Vector4 Unpack(TPixel source)
    {
        // A complete RGBA pixel is already in the order that the widening step needs.
        // Read it as a unit, just as the row conversion does.
        ulong words = Channels == 4 && ComponentShuffle<ReadOrder<TPixel>>.IsIdentity
            ? Unsafe.BitCast<TPixel, ulong>(source)
            : ReadStoredWords(source);

        return SimdUtils.UnpackUnsigned<ushort, NormalizeOperator<ushort>>(words);
    }

    /// <inheritdoc/>
    protected override TPixel Pack(Vector4 source)
        => PackUnsignedWords<TPixel>(Apply<WriteUnassociatedUnormOperator<ushort>>(source));

    /// <inheritdoc />
    protected internal override void ToVector4Core(
        Configuration configuration,
        ReadOnlySpan<TPixel> source,
        Span<Vector4> destination,
        PixelVectorRepresentation representation,
        bool compand)
    {
        if (Channels is 2 or 3 && PixelInfo.AlphaRepresentation == PixelAlphaRepresentation.None)
        {
            if (compand)
            {
                UnpackOpaque<SRgbCompanding.SdrCurve>(source, destination);
            }
            else
            {
                UnpackOpaque<CompandingUtilities.IdentityCurve>(source, destination);
            }

            return;
        }

        base.ToVector4Core(configuration, source, destination, representation, compand);
    }

    /// <inheritdoc/>
    private protected sealed override void Pack<TOperator>(ReadOnlySpan<Vector4> source, Span<TPixel> destination)
        => PackUnsignedWords<TPixel, TOperator>(source, destination);

    /// <summary>
    /// Reads the stored words in RGBA order. RGB pixels have opaque alpha.
    /// </summary>
    /// <param name="source">The stored pixel.</param>
    /// <returns>The four component values before normalization.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private protected static ulong ReadStoredWords(TPixel source)
    {
        ulong words = PixelConverter.UInt16Reader<TPixel, TPixel, ushort>.Invoke(source);
        return ComponentShuffle<ReadOrder<TPixel>>.Invoke(words);
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected sealed override void Unpack<TOperator>(ReadOnlySpan<TPixel> source, Span<Vector4> destination)
    {
        // The opaque pair and triplet kernels handle their own padding. A single color still needs full alpha.
        ulong padding = PixelInfo.AlphaRepresentation == PixelAlphaRepresentation.None ? (ulong)ushort.MaxValue << 48 : 0;
        ref ushort input = ref Unsafe.As<TPixel, ushort>(ref MemoryMarshal.GetReference(source));
        ref float output = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(destination));
        nuint count = (nuint)source.Length * 4;

        // Four words in RGBA order need no padding or shuffle. The shared loop loads
        // only the words it can widen in one instruction and leaves complete pixels.
        nuint offset = 0;
        if (Channels == 4 && ComponentShuffle<ReadOrder<TPixel>>.IsIdentity)
        {
            offset = SimdUtils.UInt16ToFloatReduce<TOperator>(ref input, ref output, count);
        }
        else
        {
            // Each register holds complete RGBA groups. A pair uses the first two words
            // of each group. The shuffle places them in their declared channels.
            if (Vector512.IsHardwareAccelerated)
            {
                nuint end = count & ~(nuint)(Vector512<ushort>.Count - 1);
                for (; offset < end; offset += (uint)Vector512<ushort>.Count)
                {
                    Load16BitComponents(ref input, (offset / 4) * (uint)Channels, Channels, out Vector512<ushort> stored);
                    stored |= Vector512.Create(padding).AsUInt16();
                    (Vector512<uint> lower, Vector512<uint> upper) = Vector512.Widen(ComponentShuffle<ReadOrder<TPixel>>.Invoke(stored));

                    Vector512<float> first = Vector512.ConvertToSingle(lower.AsInt32());
                    Vector512<float> second = Vector512.ConvertToSingle(upper.AsInt32());
                    TOperator.Apply(first).StoreUnsafe(ref output, offset);
                    TOperator.Apply(second).StoreUnsafe(ref output, offset + (uint)Vector512<float>.Count);
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                nuint end = count & ~(nuint)(Vector256<ushort>.Count - 1);
                for (; offset < end; offset += (uint)Vector256<ushort>.Count)
                {
                    Load16BitComponents(ref input, (offset / 4) * (uint)Channels, Channels, out Vector256<ushort> stored);
                    stored |= Vector256.Create(padding).AsUInt16();
                    (Vector256<uint> lower, Vector256<uint> upper) = Vector256.Widen(ComponentShuffle<ReadOrder<TPixel>>.Invoke(stored));

                    Vector256<float> first = Vector256.ConvertToSingle(lower.AsInt32());
                    Vector256<float> second = Vector256.ConvertToSingle(upper.AsInt32());
                    TOperator.Apply(first).StoreUnsafe(ref output, offset);
                    TOperator.Apply(second).StoreUnsafe(ref output, offset + (uint)Vector256<float>.Count);
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                nuint end = count & ~(nuint)(Vector128<ushort>.Count - 1);
                for (; offset < end; offset += (uint)Vector128<ushort>.Count)
                {
                    Load16BitComponents(ref input, (offset / 4) * (uint)Channels, Channels, out Vector128<ushort> stored);
                    stored |= Vector128.Create(padding).AsUInt16();
                    (Vector128<uint> lower, Vector128<uint> upper) = Vector128.Widen(ComponentShuffle<ReadOrder<TPixel>>.Invoke(stored));

                    Vector128<float> first = Vector128.ConvertToSingle(lower.AsInt32());
                    Vector128<float> second = Vector128.ConvertToSingle(upper.AsInt32());
                    TOperator.Apply(first).StoreUnsafe(ref output, offset);
                    TOperator.Apply(second).StoreUnsafe(ref output, offset + (uint)Vector128<float>.Count);
                }
            }
        }

        // Each group ends on a pixel boundary. Read only the words in the remaining pixels.
        for (int i = (int)(offset / 4); i < source.Length; i++)
        {
            destination[i] = SimdUtils.UnpackUnsigned<ushort, TOperator>(ReadStoredWords(source[i]));
        }
    }

    /// <summary>
    /// Applies <typeparamref name="TCurve"/> to each stored color plane before adding missing colors and opaque alpha.
    /// </summary>
    /// <typeparam name="TCurve">
    /// The SDR transfer curve applied to normalized RGB channels, or <see cref="CompandingUtilities.IdentityCurve"/> for no companding.
    /// </typeparam>
    /// <param name="source">The pixels with two or three color components.</param>
    /// <param name="destination">The output vectors.</param>
    // NoInlining preserves JIT inline budgets for wide companding curves. Normalized ushort samples are always in [0, 1].
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void UnpackOpaque<TCurve>(ReadOnlySpan<TPixel> source, Span<Vector4> destination)
        where TCurve : CompandingUtilities.ICompandingCurve
    {
        // Select whole planes in the same order as the scalar read. The last plane supplies opaque alpha.
        ReadOnlySpan<ushort> triplets = Unsafe.SizeOf<TPixel>() == 3 * sizeof(ushort) ? MemoryMarshal.Cast<TPixel, ushort>(source) : default;
        ref uint pairs = ref Unsafe.As<TPixel, uint>(ref MemoryMarshal.GetReference(source));
        ref float output = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(destination));
        int i = 0;

        // For pairs, normalize the packed words before padding. A two-source
        // shuffle takes the stored colors from the first register and alternating
        // zero and one values from the second. The read shuffle places each component.
        if (Vector512.IsHardwareAccelerated)
        {
            if (Unsafe.SizeOf<TPixel>() == sizeof(uint))
            {
                // The first register holds 8 pairs. Indices 16 and 17 select zero and
                // one from the padding register. Adding 8 selects the next 4 pairs
                // and the same padding values in the upper half.
                Vector256<ushort> indices = Vector256.Create((ushort)0, 1, 16, 17, 2, 3, 16, 17, 4, 5, 16, 17, 6, 7, 16, 17);
                Vector512<int> lower = Vector512.WidenLower(ComponentShuffle<ReadOrder<TPixel>>.Invoke(indices).ToVector512Unsafe()).AsInt32();
                Vector512<int> upper = lower + Vector512.Create(8);
                Vector512<int> padding = Vector512.Create(0F, 1F, 0F, 1F, 0F, 1F, 0F, 1F, 0F, 1F, 0F, 1F, 0F, 1F, 0F, 1F).AsInt32();

                for (; i <= source.Length - 8; i += 8)
                {
                    Vector256<ushort> stored = Vector256.LoadUnsafe(ref pairs, (uint)i).AsUInt16();
                    Vector512<uint> words = Vector512.WidenLower(stored.ToVector512Unsafe());
                    Vector512<int> colors = TCurve.Expand(SimdUtils.UInt16ToNormalizedFloat(words)).AsInt32();

                    ref float target = ref Unsafe.Add(ref output, (nuint)i * 4);
                    Vector512_.PermuteVar16x32x2(colors, lower, padding).AsSingle().StoreUnsafe(ref target);
                    Vector512_.PermuteVar16x32x2(colors, upper, padding).AsSingle().StoreUnsafe(ref target, 16);
                }
            }
            else
            {
                for (; i <= source.Length - 16; i += 16)
                {
                    SimdUtils.Deinterleave3(triplets, i, out Vector256<ushort> x, out Vector256<ushort> y, out Vector256<ushort> z);
                    Vector512<float> plane0 = TCurve.Expand(SimdUtils.UInt16ToNormalizedFloat(Vector512.WidenLower(x.ToVector512Unsafe())));
                    Vector512<float> plane1 = TCurve.Expand(SimdUtils.UInt16ToNormalizedFloat(Vector512.WidenLower(y.ToVector512Unsafe())));
                    Vector512<float> plane2 = TCurve.Expand(SimdUtils.UInt16ToNormalizedFloat(Vector512.WidenLower(z.ToVector512Unsafe())));

                    Vector512<float> opaque = Vector512<float>.One;
                    ComponentShuffle<ReadOrder<TPixel>>.Invoke(ref plane0, ref plane1, ref plane2, ref opaque);
                    SimdUtils.Interleave4(plane0, plane1, plane2, opaque, ref Unsafe.Add(ref output, (nuint)i * 4));
                }
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            if (Unsafe.SizeOf<TPixel>() == sizeof(uint))
            {
                // The first register holds 4 pairs. Indices 8 and 9 select zero and
                // one from the padding register. Adding 4 selects the next 2 pairs
                // and the same padding values in the upper half.
                Vector128<ushort> indices = Vector128.Create((ushort)0, 1, 8, 9, 2, 3, 8, 9);
                Vector256<int> lower = Vector256.WidenLower(ComponentShuffle<ReadOrder<TPixel>>.Invoke(indices).ToVector256Unsafe()).AsInt32();
                Vector256<int> upper = lower + Vector256.Create(4);
                Vector256<int> padding = Vector256.Create(0F, 1F, 0F, 1F, 0F, 1F, 0F, 1F).AsInt32();

                for (; i <= source.Length - 4; i += 4)
                {
                    Vector128<ushort> stored = Vector128.LoadUnsafe(ref pairs, (uint)i).AsUInt16();
                    Vector256<uint> words = Vector256.WidenLower(stored.ToVector256Unsafe());
                    Vector256<int> colors = TCurve.Expand(SimdUtils.UInt16ToNormalizedFloat(words)).AsInt32();

                    ref float target = ref Unsafe.Add(ref output, (nuint)i * 4);
                    Vector256_.PermuteVar8x32x2(colors, lower, padding).AsSingle().StoreUnsafe(ref target);
                    Vector256_.PermuteVar8x32x2(colors, upper, padding).AsSingle().StoreUnsafe(ref target, 8);
                }
            }
            else
            {
                for (; i <= source.Length - 8; i += 8)
                {
                    SimdUtils.Deinterleave3(triplets, i, out Vector128<ushort> x, out Vector128<ushort> y, out Vector128<ushort> z);
                    Vector256<float> plane0 = TCurve.Expand(SimdUtils.UInt16ToNormalizedFloat(Vector256.WidenLower(x.ToVector256Unsafe())));
                    Vector256<float> plane1 = TCurve.Expand(SimdUtils.UInt16ToNormalizedFloat(Vector256.WidenLower(y.ToVector256Unsafe())));
                    Vector256<float> plane2 = TCurve.Expand(SimdUtils.UInt16ToNormalizedFloat(Vector256.WidenLower(z.ToVector256Unsafe())));

                    Vector256<float> opaque = Vector256<float>.One;
                    ComponentShuffle<ReadOrder<TPixel>>.Invoke(ref plane0, ref plane1, ref plane2, ref opaque);
                    SimdUtils.Interleave4(plane0, plane1, plane2, opaque, ref Unsafe.Add(ref output, (nuint)i * 4));
                }
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint groups = (source.Length - i).Vector128Count<float>();

            for (nuint group = 0; group < groups; group++, i += Vector128<float>.Count)
            {
                Vector128<uint> first;
                Vector128<uint> second;
                Vector128<float> plane2;
                if (Unsafe.SizeOf<TPixel>() == sizeof(uint))
                {
                    Vector128<uint> pair = Vector128.LoadUnsafe(ref pairs, (uint)i);
                    first = pair & Vector128.Create((uint)ushort.MaxValue);
                    second = pair >> 16;
                    plane2 = Vector128<float>.Zero;
                }
                else
                {
                    SimdUtils.Deinterleave3(triplets, i, out Vector64<ushort> x, out Vector64<ushort> y, out Vector64<ushort> z);
                    first = Vector128.WidenLower(x.ToVector128Unsafe());
                    second = Vector128.WidenLower(y.ToVector128Unsafe());
                    plane2 = TCurve.Expand(SimdUtils.UInt16ToNormalizedFloat(Vector128.WidenLower(z.ToVector128Unsafe())));
                }

                Vector128<float> plane0 = TCurve.Expand(SimdUtils.UInt16ToNormalizedFloat(first));
                Vector128<float> plane1 = TCurve.Expand(SimdUtils.UInt16ToNormalizedFloat(second));

                Vector128<float> opaque = Vector128<float>.One;
                ComponentShuffle<ReadOrder<TPixel>>.Invoke(ref plane0, ref plane1, ref plane2, ref opaque);
                SimdUtils.Interleave4(plane0, plane1, plane2, opaque, ref Unsafe.Add(ref output, (nuint)i * 4));
            }
        }

        // The final pixels use the same normalization and opaque alpha as the vector paths.
        for (; i < source.Length; i++)
        {
            Vector4 pixel = SimdUtils.UnpackUnsigned<ushort, NormalizeOperator<ushort>>(ReadStoredWords(source[i]));
            destination[i] = new Vector4(TCurve.Expand(pixel.X), TCurve.Expand(pixel.Y), TCurve.Expand(pixel.Z), 1F);
        }
    }
}
