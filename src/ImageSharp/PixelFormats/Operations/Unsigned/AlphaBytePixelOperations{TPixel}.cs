// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.PixelFormats.Operations.Converters;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

/// <summary>
/// Converts a single unsigned alpha byte. Reads supply zero for each color component.
/// Writes use only alpha. Declare one alpha component and specify <see cref="PixelAlphaRepresentation.Unassociated"/>.
/// </summary>
/// <typeparam name="TPixel">The alpha-only pixel format.</typeparam>
public class AlphaBytePixelOperations<TPixel> : BytePixelOperations<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AlphaBytePixelOperations{TPixel}"/> class.
    /// </summary>
    /// <exception cref="InvalidOperationException">The pixel size is not one byte.</exception>
    public AlphaBytePixelOperations()
    {
        if (Unsafe.SizeOf<TPixel>() != sizeof(byte))
        {
            throw new InvalidOperationException("Store a single alpha byte.");
        }
    }

    /// <inheritdoc/>
    internal override InlineArray4<uint> Read(TPixel source)
    {
        InlineArray4<uint> codes = default;
        codes[3] = ColorNumerics.From8BitTo32Bit(Unsafe.BitCast<TPixel, byte>(source));
        return codes;
    }

    /// <inheritdoc/>
    internal override void Read(ReadOnlySpan<TPixel> source, Span<InlineArray4<uint>> destination)
        => PixelConverter.ExpandAlpha(
            ref MemoryMarshal.GetReference(MemoryMarshal.AsBytes(source)),
            ref Unsafe.As<InlineArray4<uint>, float>(ref MemoryMarshal.GetReference(destination)),
            source.Length);

    /// <inheritdoc/>
    internal override TPixel Write(InlineArray4<uint> source, bool associated, uint rgbDenominator)
        => Unsafe.BitCast<byte, TPixel>(ColorNumerics.From32BitTo8Bit(source[3]));

    /// <inheritdoc/>
    internal override void Write(Span<InlineArray4<uint>> source, Span<TPixel> destination, bool associated, uint rgbDenominator)
        => PixelConverter.ExtractWideAlpha(
            ref Unsafe.As<InlineArray4<uint>, uint>(ref MemoryMarshal.GetReference(source)),
            ref MemoryMarshal.GetReference(MemoryMarshal.AsBytes(destination)),
            source.Length);

    /// <inheritdoc/>
    protected override Vector4 Unpack(TPixel source)
        => new(0F, 0F, 0F, NormalizeOperator<byte>.Apply(Unsafe.BitCast<TPixel, byte>(source)));

    /// <inheritdoc/>
    protected override TPixel Pack(Vector4 source)
        => Unsafe.BitCast<byte, TPixel>((byte)MathF.Round(WriteUnassociatedUnormOperator<byte>.Apply(source.W)));

    /// <inheritdoc/>
    protected internal override void ToVector4Core(
        Configuration configuration,
        ReadOnlySpan<TPixel> source,
        Span<Vector4> destination,
        PixelVectorRepresentation representation,
        bool compand)
    {
        ref byte sourceBase = ref Unsafe.As<TPixel, byte>(ref MemoryMarshal.GetReference(source));
        ref float output = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(destination));
        int i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            // The scalar and SIMD paths give the same result as division by 255. Alpha needs no color conversion.
            // Interleave 16 alpha values with three zero planes. Each 512-bit store writes four RGBA pixels.
            const int pixelsPerStep = 16;
            Vector512<float> zero = Vector512<float>.Zero;

            for (; i <= source.Length - pixelsPerStep; i += pixelsPerStep)
            {
                Vector512<int> integers = Vector512_.Widen(Vector128.LoadUnsafe(ref sourceBase, (nuint)i));
                Vector512<float> alpha = NormalizeOperator<byte>.Apply(Vector512.ConvertToSingle(integers));
                SimdUtils.Interleave4(zero, zero, zero, alpha, ref Unsafe.Add(ref output, (nuint)i * 4));
            }
        }

        // Continue at the first pixel that the wider loop did not process. Each group contains eight pixels.
        if (Vector256.IsHardwareAccelerated)
        {
            const int pixelsPerStep = 8;
            Vector256<float> zero = Vector256<float>.Zero;

            for (; i <= source.Length - pixelsPerStep; i += pixelsPerStep)
            {
                Vector256<int> integers = Vector256_.Widen(Vector64.LoadUnsafe(ref sourceBase, (nuint)i));
                Vector256<float> alpha = NormalizeOperator<byte>.Apply(Vector256.ConvertToSingle(integers));
                SimdUtils.Interleave4(zero, zero, zero, alpha, ref Unsafe.Add(ref output, (nuint)i * 4));
            }
        }

        // Process complete groups of four pixels. Without wider SIMD, this loop starts at pixel zero.
        if (Vector128.IsHardwareAccelerated)
        {
            const int pixelsPerStep = 4;
            Vector128<float> zero = Vector128<float>.Zero;

            for (; i <= source.Length - pixelsPerStep; i += pixelsPerStep)
            {
                // A single 32-bit load reads exactly four bytes. Widen only the low lanes to keep these four alpha values.
                uint packed = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref sourceBase, (nuint)i));
                Vector128<int> integers = Vector128.WidenLower(Vector128.WidenLower(Vector128.CreateScalarUnsafe(packed).AsByte())).AsInt32();
                Vector128<float> alpha = NormalizeOperator<byte>.Apply(Vector128.ConvertToSingle(integers));
                SimdUtils.Interleave4(zero, zero, zero, alpha, ref Unsafe.Add(ref output, (nuint)i * 4));
            }
        }

        // The scalar path handles the last one to three pixels. Without SIMD, it handles the entire row.
        for (; i < source.Length; i++)
        {
            destination[i] = this.Unpack(source[i]);
        }
    }

    /// <inheritdoc/>
    protected internal override void FromVector4Core(
        Configuration configuration,
        ReadOnlySpan<Vector4> source,
        Span<TPixel> destination,
        PixelVectorRepresentation representation,
        bool compand)
    {
        ref float input = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(source));
        ref byte output = ref Unsafe.As<TPixel, byte>(ref MemoryMarshal.GetReference(destination));
        int i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            // Each of the four registers holds four RGBA pixels. Lanes 3, 7, 11 and 15 contain alpha.
            // Collect the 16 alpha values in pixel order. Limit each value to [0, 1] and multiply it by 255.
            // Round to the nearest integer with ties to even, as in the scalar packer.
            const int pixelsPerStep = 16;
            Vector512<int> gatherW = Vector512.Create(3, 7, 11, 15, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

            for (; i <= source.Length - pixelsPerStep; i += pixelsPerStep)
            {
                nuint floatOffset = (nuint)i * 4;
                Vector128<float> w0 = Vector512.ShuffleNative(Vector512.LoadUnsafe(ref input, floatOffset), gatherW).GetLower().GetLower();
                Vector128<float> w1 = Vector512.ShuffleNative(Vector512.LoadUnsafe(ref input, floatOffset + 16), gatherW).GetLower().GetLower();
                Vector128<float> w2 = Vector512.ShuffleNative(Vector512.LoadUnsafe(ref input, floatOffset + 32), gatherW).GetLower().GetLower();
                Vector128<float> w3 = Vector512.ShuffleNative(Vector512.LoadUnsafe(ref input, floatOffset + 48), gatherW).GetLower().GetLower();

                Vector512<float> gathered = Vector512.Create(Vector256.Create(w0, w1), Vector256.Create(w2, w3));
                Vector512<float> alpha = WriteUnassociatedUnormOperator<byte>.Apply(gathered);
                Vector512<uint> integers = Vector512_.ConvertToInt32RoundToEven(alpha).AsUInt32();

                // Each code fits in a byte. The two narrow operations preserve the order of all 16 pixels.
                Vector256<ushort> words = Vector256.Narrow(integers.GetLower(), integers.GetUpper());
                Vector128.Narrow(words.GetLower(), words.GetUpper()).StoreUnsafe(ref output, (nuint)i);
            }
        }

        // Continue at the first pixel that the wider loop did not process. Each group contains eight pixels.
        if (Vector256.IsHardwareAccelerated)
        {
            const int pixelsPerStep = 8;

            for (; i <= source.Length - pixelsPerStep; i += pixelsPerStep)
            {
                // The fourth plane holds the eight alpha values in pixel order.
                SimdUtils.Deinterleave4(source, i, out _, out _, out _, out Vector256<float> alpha);
                alpha = WriteUnassociatedUnormOperator<byte>.Apply(alpha);
                Vector256<uint> integers = Vector256_.ConvertToInt32RoundToEven(alpha).AsUInt32();

                // The upper eight bytes contain zeros. Store only the low eight bytes to preserve the next pixels.
                Vector128<ushort> words = Vector128.Narrow(integers.GetLower(), integers.GetUpper());
                Vector128<byte> bytes = Vector128.Narrow(words, Vector128<ushort>.Zero);
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref output, (nuint)i), bytes.AsUInt64().ToScalar());
            }
        }

        // Process complete groups of four pixels. Without wider SIMD, this loop starts at pixel zero.
        if (Vector128.IsHardwareAccelerated)
        {
            const int pixelsPerStep = 4;

            for (; i <= source.Length - pixelsPerStep; i += pixelsPerStep)
            {
                // The fourth plane holds the four alpha values in pixel order.
                SimdUtils.Deinterleave4(source, i, out _, out _, out _, out Vector128<float> alpha);
                alpha = WriteUnassociatedUnormOperator<byte>.Apply(alpha);
                Vector128<uint> integers = Vector128_.ConvertToInt32RoundToEven(alpha).AsUInt32();

                // Only the low four bytes contain alpha. A 32-bit store stays within the group.
                Vector128<ushort> words = Vector128.Narrow(integers, Vector128<uint>.Zero);
                Vector128<byte> bytes = Vector128.Narrow(words, Vector128<ushort>.Zero);
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref output, (nuint)i), bytes.AsUInt32().ToScalar());
            }
        }

        // The scalar packer applies the same limits and midpoint rule to each pixel that remains.
        for (; i < source.Length; i++)
        {
            destination[i] = this.Pack(source[i]);
        }
    }
}
