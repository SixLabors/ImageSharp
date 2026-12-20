// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Converters;
using SixLabors.ImageSharp.PixelFormats.Operations.Shuffle;

namespace SixLabors.ImageSharp.PixelFormats.Operations;

/// <summary>
/// Preserves unsigned component codes across formats. Each family reads and writes its own storage.
/// </summary>
/// <remarks>
/// Conversions between unsigned formats use integer codes. Overrides for vector conversions do not affect these transfers.
/// For a different numeric encoding, derive from <see cref="PixelOperations{TPixel}"/>.
/// Specify how to read and write each pixel.
/// </remarks>
/// <typeparam name="TPixel">The stored pixel.</typeparam>
public abstract class UnsignedPixelOperations<TPixel> : PixelOperations<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="UnsignedPixelOperations{TPixel}"/> class.
    /// </summary>
    private protected UnsignedPixelOperations()
    {
    }

    /// <inheritdoc/>
    internal sealed override UnsignedPixelOperations<TPixel> Unsigned => this;

    /// <summary>
    /// Gets the denominator that represents all three source colors exactly.
    /// For example, a byte uses 255. A 5-6-5 pixel needs a common multiple of 31 and 63.
    /// </summary>
    internal virtual uint RgbDenominator => uint.MaxValue;

    /// <summary>
    /// Gets the number of stored components for a direct channel copy.
    /// </summary>
    internal static int Channels => WriteOrder<TPixel>.ComponentCount;

    /// <summary>
    /// Gets a value indicating whether the packed fields fit the range of the direct 16-bit conversion.
    /// </summary>
    internal virtual bool CanUsePacked16Kernels => false;

    /// <summary>
    /// Gets a value indicating whether each stored byte is a grayscale palette index.
    /// </summary>
    internal virtual bool IsLuminanceByte => false;

    /// <summary>
    /// Determines whether the destination must change the association of the source colors.
    /// </summary>
    /// <remarks>
    /// If the destination precision changes, the stored alpha can change. Associated RGB must use the new alpha code.
    /// A shuffle alone preserves all codes, even at zero alpha.
    /// </remarks>
    /// <param name="associated">Whether the source stores associated colors.</param>
    /// <param name="rgbDenominator">The common denominator of the source RGB components.</param>
    /// <returns>True if the destination needs an alpha calculation.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool RequiresAlphaConversion(bool associated, uint rgbDenominator)
        => associated != IsAssociated || (associated && rgbDenominator != this.RgbDenominator);

    /// <summary>
    /// Copies one stored pixel. Families that share a packed representation can keep the original codes.
    /// </summary>
    /// <typeparam name="TDestination">The destination format.</typeparam>
    /// <param name="source">The stored pixel.</param>
    /// <param name="writer">The operations that own the destination.</param>
    /// <returns>The converted pixel.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal TDestination CopyTo<TDestination>(TPixel source, UnsignedPixelOperations<TDestination> writer)
        where TDestination : unmanaged, IPixel<TDestination>
    {
        // The reader supplies the precision that the writer accepts. A uint holds four bytes. A ulong holds four words.
        uint denominator = this.RgbDenominator;
        if (!writer.RequiresAlphaConversion(IsAssociated, denominator))
        {
            if (writer is IPackedPixelWriter<TDestination, uint> bytes && this is IPackedPixelReader<TPixel, uint> byteReader)
            {
                return bytes.WritePacked(byteReader.ReadPacked(source));
            }

            if (writer is IPackedPixelWriter<TDestination, ulong> words && this is IPackedPixelReader<TPixel, ulong> wordReader)
            {
                return words.WritePacked(wordReader.ReadPacked(source));
            }
        }

        // The general writer uses the original precision when it changes alpha.
        return writer.Write(this.Read(source), IsAssociated, denominator);
    }

    /// <summary>
    /// Copies unsigned components at their full precision. A family can copy a compatible row directly.
    /// </summary>
    /// <typeparam name="TDestination">The destination format.</typeparam>
    /// <param name="source">The stored pixels.</param>
    /// <param name="destination">The destination row.</param>
    /// <param name="writer">The operations that own the destination.</param>
    internal virtual void CopyTo<TDestination>(ReadOnlySpan<TPixel> source, Span<TDestination> destination, UnsignedPixelOperations<TDestination> writer)
        where TDestination : unmanaged, IPixel<TDestination>
    {
        // The reader can write directly to a straight RGBA pixel with four 32-bit components.
        // Only the operations that own this layout can select it.
        if (!IsAssociated && writer.Encoding == ComponentEncoding.Unorm32 && UnsignedPixelOperations<TDestination>.Channels == 4 &&
            ComponentShuffle<WriteOrder<TDestination>>.IsIdentity)
        {
            this.Read(source, MemoryMarshal.Cast<TDestination, InlineArray4<uint>>(destination));
            return;
        }

        // Each pixel occupies four uint values in RGBA order. These values retain codes that a float cannot represent.
        // The writer can overwrite this block. The next read replaces only the part that the writer needs.
        InlineArray64<InlineArray4<uint>> buffer = default;
        Span<InlineArray4<uint>> pixels = buffer;
        uint denominator = this.RgbDenominator;
        while (!source.IsEmpty)
        {
            int count = Math.Min(source.Length, pixels.Length);
            Span<InlineArray4<uint>> block = pixels[..count];
            this.Read(source[..count], block);
            writer.Write(block, destination[..count], IsAssociated, denominator);

            source = source[count..];
            destination = destination[count..];
        }
    }

    /// <summary>
    /// Replaces the opacity of a color for a destination with associated alpha.
    /// The source alpha remains the divisor until the conversion to the new alpha range.
    /// </summary>
    /// <param name="codes">The source components in RGBA order.</param>
    /// <param name="associated">Whether the original RGB values are multiplied by alpha.</param>
    /// <param name="alpha">The new opacity.</param>
    /// <returns>The stored pixel with the new opacity.</returns>
    internal TPixel ReplaceAlpha(InlineArray4<uint> codes, bool associated, float alpha)
    {
        // Associated byte and word formats use the same precision for RGB and alpha.
        // The ratio of the two maxima expands each rounded code to 32 bits without a second rounding step.
        uint maximum = this.RgbDenominator;
        uint opacity = (uint)MathF.Round(alpha * maximum);
        uint repeat = uint.MaxValue / maximum;
        InlineArray4<uint> result = default;
        result[0] = PixelConverter.ScaleChannel(codes[0], codes[3], opacity, associated) * repeat;
        result[1] = PixelConverter.ScaleChannel(codes[1], codes[3], opacity, associated) * repeat;
        result[2] = PixelConverter.ScaleChannel(codes[2], codes[3], opacity, associated) * repeat;
        result[3] = opacity * repeat;

        return this.Write(result, true, maximum);
    }

    /// <summary>
    /// Reads one pixel as four 32-bit RGBA codes. Each code retains the source alpha representation.
    /// </summary>
    /// <param name="source">The stored pixel.</param>
    /// <returns>The four component codes.</returns>
    internal abstract InlineArray4<uint> Read(TPixel source);

    /// <summary>
    /// Reads 32-bit RGBA codes in the source alpha representation.
    /// A byte repeats four times and a word repeats twice. Both expansions preserve the original fraction.
    /// </summary>
    /// <param name="source">The source pixels.</param>
    /// <param name="destination">One set of component codes per pixel.</param>
    internal abstract void Read(ReadOnlySpan<TPixel> source, Span<InlineArray4<uint>> destination);

    /// <summary>
    /// Converts four RGBA codes to a pixel at the destination precision.
    /// </summary>
    /// <param name="source">The four component codes.</param>
    /// <param name="associated">Whether the RGB codes include alpha.</param>
    /// <param name="rgbDenominator">The common denominator of the source RGB codes.</param>
    /// <returns>The stored pixel.</returns>
    internal abstract TPixel Write(InlineArray4<uint> source, bool associated, uint rgbDenominator);

    /// <summary>
    /// Writes the components in destination order. Each code rounds once at the destination precision.
    /// </summary>
    /// <param name="source">The scratch block from Read. The writer can reuse this storage.</param>
    /// <param name="destination">The destination pixels.</param>
    /// <param name="associated">Whether RGB includes the source alpha.</param>
    /// <param name="rgbDenominator">The common denominator of the source RGB codes.</param>
    internal abstract void Write(Span<InlineArray4<uint>> source, Span<TPixel> destination, bool associated, uint rgbDenominator);
}
