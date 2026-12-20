// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers.Shuffle;
using SixLabors.ImageSharp.PixelFormats.Operations.Converters;
using SixLabors.ImageSharp.PixelFormats.Operations.Shuffle;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

/// <summary>
/// Converts one to four unsigned byte components in any order.
/// </summary>
/// <remarks>
/// Declare the components in storage order in <see cref="PixelComponentInfo"/>. Store them consecutively without padding.
/// Missing colors read as zero. Missing alpha reads as one.
/// If the pixel stores straight alpha, specify <see cref="PixelAlphaRepresentation.Unassociated"/>.
/// If the pixel omits alpha, specify <see cref="PixelAlphaRepresentation.None"/>.
/// For colors multiplied by alpha, use <see cref="AssociatedBytePixelOperations{TPixel}"/>.
/// </remarks>
/// <typeparam name="TPixel">The pixel format with straight colors and optional alpha.</typeparam>
public class BytePixelOperations<TPixel>
    : UnsignedPixelOperations<TPixel, byte>, IPackedPixelReader<TPixel, uint>, IPackedPixelWriter<TPixel, uint>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <inheritdoc/>
    internal sealed override ComponentEncoding Encoding => ComponentEncoding.Unorm8;

    /// <summary>
    /// Gets the padding before the read shuffle. Without a stored alpha, the fourth slot is opaque.
    /// </summary>
    internal static uint Padding => PixelInfo.AlphaRepresentation == PixelAlphaRepresentation.None ? 0xFF000000U : 0;

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    uint IPackedPixelReader<TPixel, uint>.ReadPacked(TPixel source) => ReadBytes(source);

    /// <inheritdoc/>
    internal override void CopyTo<TDestination>(ReadOnlySpan<TPixel> source, Span<TDestination> destination, UnsignedPixelOperations<TDestination> writer)
    {
        if (writer.RequiresAlphaConversion(IsAssociated, this.RgbDenominator))
        {
            base.CopyTo(source, destination, writer);
            return;
        }

        // Equal orders need only a byte-to-word expansion. The output is twice
        // as wide. Repeat each byte in both halves of its destination word.
        if (writer.Encoding == ComponentEncoding.Unorm16 &&
            Channels == UnsignedPixelOperations<TDestination>.Channels &&
            WriteOrder<TPixel>.Order == WriteOrder<TDestination>.Order)
        {
            PixelConverter.ScaleUnorm8To16(MemoryMarshal.AsBytes(source), MemoryMarshal.Cast<TDestination, ushort>(destination));
            return;
        }

        if (writer.CanUsePacked16Kernels && WriteOrder<TPixel>.HasRgb)
        {
            PixelConverter.Packed16Kernels<TPixel, TDestination>.PackFromBytes(source, destination);
            return;
        }

        base.CopyTo(source, destination, writer);
    }

    /// <inheritdoc/>
    internal override InlineArray4<uint> Read(TPixel source)
        => PixelConverter.ScaleUnormTo32<byte>(ReadBytes(source));

    /// <inheritdoc/>
    internal override void Read(ReadOnlySpan<TPixel> source, Span<InlineArray4<uint>> destination)
    {
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(source);
        Span<uint> codes = MemoryMarshal.Cast<InlineArray4<uint>, uint>(destination);
        if (Channels == 4 && ComponentShuffle<ReadOrder<TPixel>>.IsIdentity)
        {
            PixelConverter.ScaleUnorm8To32(bytes, codes);
            return;
        }

        // Put RGBA bytes in the last quarter of the output. Widen from the start.
        // Each SIMD load consumes its bytes before the wider store can overwrite them.
        Span<byte> rgba = MemoryMarshal.AsBytes(destination)[^(source.Length * 4)..];
        Convert8BitComponents<TPixel, uint, ComponentShuffle<ReadOrder<TPixel>>>(source, MemoryMarshal.Cast<byte, uint>(rgba), Padding);

        PixelConverter.ScaleUnorm8To32(rgba, codes);
    }

    /// <inheritdoc/>
    internal override TPixel Write(InlineArray4<uint> source, bool associated, uint rgbDenominator)
        => WritePacked((uint)this.PackCodes(source, associated, rgbDenominator));

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    TPixel IPackedPixelWriter<TPixel, uint>.WritePacked(uint source) => WritePacked(source);

    /// <summary>
    /// Places the RGBA components in storage order and keeps only the components in the pixel.
    /// </summary>
    /// <param name="source">Four packed components in RGBA order.</param>
    /// <returns>The stored pixel.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private protected static TPixel WritePacked(uint source)
    {
        // The first slots contain exactly the bytes declared by the destination.
        uint packed = ComponentShuffle<WriteOrder<TPixel>>.Invoke(source);
        return StorePackedComponents<TPixel>(packed);
    }

    /// <inheritdoc/>
    internal override void Write(Span<InlineArray4<uint>> source, Span<TPixel> destination, bool associated, uint rgbDenominator)
    {
        Span<byte> target = MemoryMarshal.AsBytes(destination);
        bool direct = Channels == 4 && ComponentShuffle<WriteOrder<TPixel>>.IsIdentity;
        Span<byte> rgba = direct ? target : MemoryMarshal.AsBytes(source)[..(source.Length * 4)];
        if (IsAssociated && this.RequiresAlphaConversion(associated, rgbDenominator))
        {
            PixelConverter.ScalePixels(source, rgba, associated, IsAssociated);
        }
        else
        {
            PixelConverter.ScaleUnorm32To8(source, rgba, associated && !IsAssociated);
        }

        if (!direct)
        {
            Convert8BitComponents<uint, TPixel, ComponentShuffle<WriteOrder<TPixel>>>(MemoryMarshal.Cast<byte, uint>(rgba), destination, 0);
        }
    }

    /// <inheritdoc/>
    protected override Vector4 Unpack(TPixel source)
        => SimdUtils.UnpackUnsigned<byte, NormalizeOperator<byte>>(ReadBytes(source));

    /// <inheritdoc/>
    protected override TPixel Pack(Vector4 source)
        => WritePacked(SimdUtils.NormalizedFloatToByteSaturate(source));

    /// <summary>
    /// Loads the stored bytes into RGBA order without changing the alpha representation.
    /// </summary>
    /// <param name="source">The stored pixel.</param>
    /// <returns>The four bytes in RGBA order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private protected static uint ReadBytes(TPixel source)
    {
        uint packed = (uint)LoadPackedComponents(source) | Padding;
        return ComponentShuffle<ReadOrder<TPixel>>.Invoke(packed);
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected sealed override void Unpack<TOperator>(ReadOnlySpan<TPixel> source, Span<Vector4> destination)
    {
        if (source.IsEmpty)
        {
            return;
        }

        ReadOnlySpan<byte> bytes;
        if (Channels < 4)
        {
            // Expand short pixels at the end of the output. Each load consumes its
            // bytes before the wider store can overwrite them.
            Span<byte> rgba = MemoryMarshal.AsBytes(destination)[^(source.Length * 4)..];
            Convert8BitComponents<TPixel, uint, ComponentShuffle<ReadOrder<TPixel>>>(source, MemoryMarshal.Cast<byte, uint>(rgba), Padding);
            bytes = rgba;
        }
        else
        {
            bytes = MemoryMarshal.AsBytes(source);
            if (!ComponentShuffle<ReadOrder<TPixel>>.IsIdentity)
            {
                SimdUtils.ByteToFloat<TOperator, ComponentShuffle<ReadOrder<TPixel>>>(bytes, destination);
                return;
            }
        }

        // The identity shuffle lets the JIT combine the load and the widening instruction.
        SimdUtils.ByteToFloat<TOperator, XYZWShuffle4>(bytes, destination);
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected sealed override void Pack<TOperator>(ReadOnlySpan<Vector4> source, Span<TPixel> destination)
    {
        Span<byte> bytes = MemoryMarshal.AsBytes(destination);
        if (Channels <= 2)
        {
            // Pack four pixels at a time. The same store handles signed and unsigned bytes.
            int i = 0;
            if (Vector128.IsHardwareAccelerated)
            {
                ref Vector4 first = ref MemoryMarshal.GetReference(source);
                for (; i <= source.Length - 4; i += 4)
                {
                    ref Vector128<float> group = ref Unsafe.As<Vector4, Vector128<float>>(ref Unsafe.Add(ref first, i));
                    Vector128<byte> rgba = SimdUtils.HwIntrinsics.PackByteMagnitudes<TOperator>(ref group);
                    Store8BitComponents(ComponentShuffle<WriteOrder<TPixel>>.Invoke(rgba), ref destination[i], 4);
                }
            }

            for (; i < source.Length; i++)
            {
                destination[i] = WritePacked(SimdUtils.PackByteMagnitudes(Apply<TOperator>(source[i])));
            }

            return;
        }

        if (Channels == 3)
        {
            // Shuffle while each pixel still occupies four bytes. The store omits
            // the fourth byte of every pixel, including the last pixel of the row.
            SimdUtils.PackByteMagnitudesSlice3<TOperator, ComponentShuffle<WriteOrder<TPixel>>>(source, bytes);
            return;
        }

        // Reuse the same packer for all formats in RGBA order. Other layouts shuffle
        // the packed bytes before the store, without a second pass over the destination.
        ReadOnlySpan<float> components = MemoryMarshal.Cast<Vector4, float>(source);
        if (ComponentShuffle<WriteOrder<TPixel>>.IsIdentity)
        {
            SimdUtils.PackByteMagnitudes<TOperator, XYZWShuffle4>(components, bytes);
        }
        else
        {
            SimdUtils.PackByteMagnitudes<TOperator, ComponentShuffle<WriteOrder<TPixel>>>(components, bytes);
        }
    }
}
