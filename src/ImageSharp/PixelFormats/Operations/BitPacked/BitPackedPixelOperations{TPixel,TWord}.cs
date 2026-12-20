// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles.Companding;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.PixelFormats.Operations.Converters;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.BitPacked;

/// <summary>
/// Converts one to four fields in an unsigned 16-bit or 32-bit word. The fields store RGB components or straight alpha.
/// </summary>
/// <remarks>
/// Declare each field in order from the least significant bit. Each field occupies one to ten consecutive bits.
/// Use only the high end of the word for unused bits. The packed value must match the bits of the pixel.
/// </remarks>
/// <typeparam name="TPixel">The bit-packed pixel struct implementing <see cref="IPackedPixel{TWord}"/>.</typeparam>
/// <typeparam name="TWord">The underlying packed word (<see cref="ushort"/> or <see cref="uint"/>).</typeparam>
public abstract class BitPackedPixelOperations<TPixel, TWord> : UnsignedPixelOperations<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>, IPackedPixel<TWord>
    where TWord : unmanaged, IBinaryInteger<TWord>, IUnsignedNumber<TWord>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="BitPackedPixelOperations{TPixel, TWord}"/> class.
    /// </summary>
    /// <exception cref="InvalidOperationException">The pixel size does not match the packed word.</exception>
    private protected BitPackedPixelOperations()
    {
        // Each row access moves one complete packed word per pixel.
        if (Unsafe.SizeOf<TWord>() != Unsafe.SizeOf<TPixel>())
        {
            throw new InvalidOperationException("A packed pixel must occupy one storage word.");
        }

        // The least common multiple gives all three colors the same denominator without rounding.
        // For a 5-6-5 pixel, the denominator is 31 * 63. This preserves exact midpoints in the luminance calculation.
        this.RgbDenominator = (uint)Numerics.LeastCommonMultiple(
            Numerics.LeastCommonMultiple((int)PackedFields<TPixel>.ChannelDivisors.X, (int)PackedFields<TPixel>.ChannelDivisors.Y),
            (int)PackedFields<TPixel>.ChannelDivisors.Z);
    }

    /// <inheritdoc/>
    internal override uint RgbDenominator { get; }

    /// <inheritdoc/>
    internal override InlineArray4<uint> Read(TPixel source)
        => PixelConverter.ReadFields<TPixel>(uint.CreateTruncating(source.PackedValue));

    /// <inheritdoc/>
    internal override void Read(ReadOnlySpan<TPixel> source, Span<InlineArray4<uint>> destination)
        => PixelConverter.ReadFields<TWord, TPixel>(ref Unsafe.As<TPixel, TWord>(ref MemoryMarshal.GetReference(source)), destination);

    /// <inheritdoc/>
    internal override TPixel Write(InlineArray4<uint> source, bool associated, uint rgbDenominator)
        => Store(PixelConverter.PackWideFields<TPixel>(source, associated));

    /// <inheritdoc/>
    internal override void Write(Span<InlineArray4<uint>> source, Span<TPixel> destination, bool associated, uint rgbDenominator)
        => PixelConverter.PackWideFields<TWord, TPixel>(
            source,
            ref Unsafe.As<TPixel, TWord>(ref MemoryMarshal.GetReference(destination)),
            associated);

    /// <inheritdoc />
    protected override Vector4 Unpack(TPixel source) => Unpack<CompandingUtilities.IdentityCurve, IdentityOperator>(source);

    /// <inheritdoc />
    protected override TPixel Pack(Vector4 source) => Pack<IdentityOperator, CompandingUtilities.IdentityCurve>(source);

    /// <inheritdoc />
    protected internal override void ToVector4Core(
        Configuration configuration,
        ReadOnlySpan<TPixel> source,
        Span<Vector4> destination,
        PixelVectorRepresentation representation,
        bool compand)
    {
        if (PackedFields<TPixel>.HasAlpha && (representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized))
        {
            if (compand)
            {
                Unpack<SRgbCompanding.SdrCurve, AssociatedAlphaOperator>(source, destination);
            }
            else
            {
                Unpack<CompandingUtilities.IdentityCurve, AssociatedAlphaOperator>(source, destination);
            }
        }
        else if (compand)
        {
            Unpack<SRgbCompanding.SdrCurve, IdentityOperator>(source, destination);
        }
        else
        {
            Unpack<CompandingUtilities.IdentityCurve, IdentityOperator>(source, destination);
        }
    }

    /// <inheritdoc />
    protected internal override void FromVector4Core(
        Configuration configuration,
        ReadOnlySpan<Vector4> source,
        Span<TPixel> destination,
        PixelVectorRepresentation representation,
        bool compand)
    {
        if (representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized)
        {
            if (compand)
            {
                Pack<UnassociatedAlphaOperator, SRgbCompanding.SdrCurve>(source, destination);
            }
            else
            {
                Pack<UnassociatedAlphaOperator, CompandingUtilities.IdentityCurve>(source, destination);
            }
        }
        else if (compand)
        {
            Pack<IdentityOperator, SRgbCompanding.SdrCurve>(source, destination);
        }
        else
        {
            Pack<IdentityOperator, CompandingUtilities.IdentityCurve>(source, destination);
        }
    }

    /// <summary>
    /// Reads one stored word for a single pixel or the end of a row.
    /// </summary>
    /// <typeparam name="TCurve">The curve for straight RGB.</typeparam>
    /// <typeparam name="TAlpha">The output alpha operation.</typeparam>
    /// <param name="source">The stored pixel.</param>
    /// <returns>The converted components.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector4 Unpack<TCurve, TAlpha>(TPixel source)
        where TCurve : CompandingUtilities.ICompandingCurve
        where TAlpha : struct, IRgbaOperator
    {
        uint packed = uint.CreateTruncating(source.PackedValue);
        int rBits = (int)((packed >>> PackedFields<TPixel>.RedShift) & PackedFields<TPixel>.RedMask);
        int gBits = (int)((packed >>> PackedFields<TPixel>.GreenShift) & PackedFields<TPixel>.GreenMask);
        int bBits = (int)((packed >>> PackedFields<TPixel>.BlueShift) & PackedFields<TPixel>.BlueMask);

        // A pixel without alpha uses one for both the alpha code and its divisor.
        int aBits = PackedFields<TPixel>.HasAlpha ? (int)((packed >>> PackedFields<TPixel>.AlphaShift) & PackedFields<TPixel>.AlphaMask) : 1;

        Vector4 normalized = new Vector4(rBits, gBits, bBits, aBits) / PackedFields<TPixel>.ChannelDivisors;

        // The transfer curve affects RGB only. Apply alpha after expansion.
        Vector4 expanded = new(TCurve.Expand(normalized.X), TCurve.Expand(normalized.Y), TCurve.Expand(normalized.Z), normalized.W);
        return Apply<TAlpha>(expanded);
    }

    /// <summary>
    /// Writes one pixel using the masks and shifts of the storage layout.
    /// </summary>
    /// <typeparam name="TPreAlpha">The input alpha operation.</typeparam>
    /// <typeparam name="TCurve">The curve for straight RGB.</typeparam>
    /// <param name="source">One RGBA vector.</param>
    /// <returns>The packed pixel.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TPixel Pack<TPreAlpha, TCurve>(Vector4 source)
        where TPreAlpha : struct, IRgbaOperator
        where TCurve : CompandingUtilities.ICompandingCurve
        => Store(PackBitFields<TPixel, TCurve>(Apply<TPreAlpha>(source)));

    /// <summary>
    /// Stores the packed bits in a word of the format's declared width.
    /// </summary>
    /// <param name="packed">The combined component fields.</param>
    /// <returns>The stored pixel.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TPixel Store(uint packed)
    {
        TPixel pixel = default;
        pixel.PackedValue = TWord.CreateTruncating(packed);
        return pixel;
    }

    /// <summary>
    /// Unpacks bit-packed pixels into normalized RGBA vectors, applies <typeparamref name="TCurve"/> to RGB planes,
    /// and applies <typeparamref name="TAlpha"/> before storing each pixel.
    /// </summary>
    /// <typeparam name="TCurve">The SDR transfer curve, or <see cref="CompandingUtilities.IdentityCurve"/> for no companding.</typeparam>
    /// <typeparam name="TAlpha">The register-level alpha operator applied after interleaving.</typeparam>
    /// <param name="source">The packed source pixels.</param>
    /// <param name="destination">The destination vectors.</param>
    // A separate method gives the JIT an independent inlining budget for each combination of curve and alpha operator.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Unpack<TCurve, TAlpha>(ReadOnlySpan<TPixel> source, Span<Vector4> destination)
        where TCurve : CompandingUtilities.ICompandingCurve
        where TAlpha : struct, IRgbaOperator
    {
        ref TWord input = ref Unsafe.As<TPixel, TWord>(ref MemoryMarshal.GetReference(source));
        ref float output = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(destination));
        int i = 0;

        // Each field contains at most ten bits. All codes from 0 to 1023 fit in a signed integer and convert exactly to float.
        // Division by the same field maximum as the scalar path gives the same normalized value.
        if (Vector512.IsHardwareAccelerated)
        {
            // Each iteration reads 16 pixels. Four separate registers hold red, green, blue and alpha in pixel order.
            nuint groups = (source.Length - i).Vector512Count<float>();
            Vector512<uint> redMask = Vector512.Create(PackedFields<TPixel>.RedMask);
            Vector512<uint> greenMask = Vector512.Create(PackedFields<TPixel>.GreenMask);
            Vector512<uint> blueMask = Vector512.Create(PackedFields<TPixel>.BlueMask);
            Vector512<float> redMax = Vector512.Create(PackedFields<TPixel>.ChannelDivisors.X);
            Vector512<float> greenMax = Vector512.Create(PackedFields<TPixel>.ChannelDivisors.Y);
            Vector512<float> blueMax = Vector512.Create(PackedFields<TPixel>.ChannelDivisors.Z);
            Vector512<uint> alphaMask = Vector512.Create(PackedFields<TPixel>.AlphaMask);
            Vector512<float> alphaMax = Vector512.Create((float)PackedFields<TPixel>.AlphaMask);

            for (nuint group = 0; group < groups; group++, i += Vector512<float>.Count)
            {
                // Each shift moves a field to the low bits. The mask removes the adjacent fields.
                LoadPacked(ref input, (nuint)i, out Vector512<uint> packed);
                Vector512<uint> rBits = (packed >>> PackedFields<TPixel>.RedShift) & redMask;
                Vector512<uint> gBits = (packed >>> PackedFields<TPixel>.GreenShift) & greenMask;
                Vector512<uint> bBits = (packed >>> PackedFields<TPixel>.BlueShift) & blueMask;

                // Each plane uses its own maximum. Separate RGB planes keep alpha out of the color conversion.
                Vector512<float> r = TCurve.Expand(Vector512.ConvertToSingle(rBits.AsInt32()) / redMax);
                Vector512<float> g = TCurve.Expand(Vector512.ConvertToSingle(gBits.AsInt32()) / greenMax);
                Vector512<float> b = TCurve.Expand(Vector512.ConvertToSingle(bBits.AsInt32()) / blueMax);

                Vector512<float> a;
                if (PackedFields<TPixel>.HasAlpha)
                {
                    // A one-bit alpha code is already zero or one. No division is necessary.
                    Vector512<uint> aBits = (packed >>> PackedFields<TPixel>.AlphaShift) & alphaMask;
                    a = PackedFields<TPixel>.AlphaMask == 1
                        ? Vector512.ConvertToSingle(aBits.AsInt32())
                        : Vector512.ConvertToSingle(aBits.AsInt32()) / alphaMax;
                }
                else
                {
                    // A pixel without an alpha field has full opacity in every lane.
                    a = Vector512<float>.One;
                }

                // Interleave4 restores RGBA order before the alpha operation. Each pixel occupies four floats.
                SimdUtils.Interleave4<TAlpha>(r, g, b, a, ref Unsafe.Add(ref output, (nuint)i * 4));
            }
        }

        // The next loop processes each group of eight unread pixels.
        if (Vector256.IsHardwareAccelerated)
        {
            // Each iteration converts eight pixels from separate color planes to 32 interleaved floats.
            nuint groups = (source.Length - i).Vector256Count<float>();
            Vector256<uint> redMask = Vector256.Create(PackedFields<TPixel>.RedMask);
            Vector256<uint> greenMask = Vector256.Create(PackedFields<TPixel>.GreenMask);
            Vector256<uint> blueMask = Vector256.Create(PackedFields<TPixel>.BlueMask);
            Vector256<float> redMax = Vector256.Create(PackedFields<TPixel>.ChannelDivisors.X);
            Vector256<float> greenMax = Vector256.Create(PackedFields<TPixel>.ChannelDivisors.Y);
            Vector256<float> blueMax = Vector256.Create(PackedFields<TPixel>.ChannelDivisors.Z);
            Vector256<uint> alphaMask = Vector256.Create(PackedFields<TPixel>.AlphaMask);
            Vector256<float> alphaMax = Vector256.Create((float)PackedFields<TPixel>.AlphaMask);

            for (nuint group = 0; group < groups; group++, i += Vector256<float>.Count)
            {
                // Each lane holds one packed pixel. A separate shift and mask select each color.
                LoadPacked(ref input, (nuint)i, out Vector256<uint> packed);
                Vector256<uint> rBits = (packed >>> PackedFields<TPixel>.RedShift) & redMask;
                Vector256<uint> gBits = (packed >>> PackedFields<TPixel>.GreenShift) & greenMask;
                Vector256<uint> bBits = (packed >>> PackedFields<TPixel>.BlueShift) & blueMask;

                // Each RGB plane uses the same curve. Alpha stays linear.
                Vector256<float> r = TCurve.Expand(Vector256.ConvertToSingle(rBits.AsInt32()) / redMax);
                Vector256<float> g = TCurve.Expand(Vector256.ConvertToSingle(gBits.AsInt32()) / greenMax);
                Vector256<float> b = TCurve.Expand(Vector256.ConvertToSingle(bBits.AsInt32()) / blueMax);

                Vector256<float> a;
                if (PackedFields<TPixel>.HasAlpha)
                {
                    // A one-bit alpha code already represents the normalized value.
                    Vector256<uint> aBits = (packed >>> PackedFields<TPixel>.AlphaShift) & alphaMask;
                    a = PackedFields<TPixel>.AlphaMask == 1
                        ? Vector256.ConvertToSingle(aBits.AsInt32())
                        : Vector256.ConvertToSingle(aBits.AsInt32()) / alphaMax;
                }
                else
                {
                    a = Vector256<float>.One;
                }

                // Interleave4 restores RGBA order before the alpha operation. Each pixel occupies four floats.
                SimdUtils.Interleave4<TAlpha>(r, g, b, a, ref Unsafe.Add(ref output, (nuint)i * 4));
            }
        }

        // The next loop processes each group of four unread pixels.
        if (Vector128.IsHardwareAccelerated)
        {
            // Each iteration converts four pixels from separate color planes to 16 interleaved floats.
            nuint groups = (source.Length - i).Vector128Count<float>();
            Vector128<uint> redMask = Vector128.Create(PackedFields<TPixel>.RedMask);
            Vector128<uint> greenMask = Vector128.Create(PackedFields<TPixel>.GreenMask);
            Vector128<uint> blueMask = Vector128.Create(PackedFields<TPixel>.BlueMask);
            Vector128<float> redMax = Vector128.Create(PackedFields<TPixel>.ChannelDivisors.X);
            Vector128<float> greenMax = Vector128.Create(PackedFields<TPixel>.ChannelDivisors.Y);
            Vector128<float> blueMax = Vector128.Create(PackedFields<TPixel>.ChannelDivisors.Z);
            Vector128<uint> alphaMask = Vector128.Create(PackedFields<TPixel>.AlphaMask);
            Vector128<float> alphaMax = Vector128.Create((float)PackedFields<TPixel>.AlphaMask);

            for (nuint group = 0; group < groups; group++, i += Vector128<float>.Count)
            {
                // Load 4 packed words in pixel order [p0 .. p3] without reading past the 4-pixel group.
                LoadPacked(ref input, (nuint)i, out Vector128<uint> packed);
                Vector128<uint> rBits = (packed >>> PackedFields<TPixel>.RedShift) & redMask;
                Vector128<uint> gBits = (packed >>> PackedFields<TPixel>.GreenShift) & greenMask;
                Vector128<uint> bBits = (packed >>> PackedFields<TPixel>.BlueShift) & blueMask;

                Vector128<float> r = TCurve.Expand(Vector128.ConvertToSingle(rBits.AsInt32()) / redMax);
                Vector128<float> g = TCurve.Expand(Vector128.ConvertToSingle(gBits.AsInt32()) / greenMax);
                Vector128<float> b = TCurve.Expand(Vector128.ConvertToSingle(bBits.AsInt32()) / blueMax);

                Vector128<float> a;
                if (PackedFields<TPixel>.HasAlpha)
                {
                    Vector128<uint> aBits = (packed >>> PackedFields<TPixel>.AlphaShift) & alphaMask;
                    a = PackedFields<TPixel>.AlphaMask == 1
                        ? Vector128.ConvertToSingle(aBits.AsInt32())
                        : Vector128.ConvertToSingle(aBits.AsInt32()) / alphaMax;
                }
                else
                {
                    a = Vector128<float>.One;
                }

                // Interleave4 restores RGBA order before the alpha operation. Each pixel occupies four floats.
                SimdUtils.Interleave4<TAlpha>(r, g, b, a, ref Unsafe.Add(ref output, (nuint)i * 4));
            }
        }

        // Use the single-pixel operation for the remainder or for the full row without SIMD.
        for (; i < source.Length; i++)
        {
            destination[i] = Unpack<TCurve, TAlpha>(source[i]);
        }
    }

    /// <summary>
    /// Applies <typeparamref name="TPreAlpha"/>, clamps and compresses RGB via <typeparamref name="TCurve"/>, and packs
    /// normalized vectors into bit-packed pixel words in one pass.
    /// </summary>
    /// <typeparam name="TPreAlpha">
    /// The alpha step applied before deinterleaving (<see cref="IdentityOperator"/> or <see cref="UnassociatedAlphaOperator"/>).
    /// </typeparam>
    /// <typeparam name="TCurve">The SDR transfer curve, or <see cref="CompandingUtilities.IdentityCurve"/> for no companding.</typeparam>
    /// <param name="source">The source RGBA vectors.</param>
    /// <param name="destination">The destination bit-packed pixels.</param>
    // A separate method gives the JIT an independent inlining budget for each combination of curve and alpha operator.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Pack<TPreAlpha, TCurve>(ReadOnlySpan<Vector4> source, Span<TPixel> destination)
        where TPreAlpha : struct, IRgbaOperator
        where TCurve : CompandingUtilities.ICompandingCurve
    {
        ref float input = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(source));
        ref TWord output = ref Unsafe.As<TPixel, TWord>(ref MemoryMarshal.GetReference(destination));
        int i = 0;

        // Each group starts with four registers of RGBA pixels. The alpha operator supplies straight colors before the split into planes.
        // Each color uses its own field maximum. The bounds keep every rounded code inside its field.
        // The final shifts align the fields in a single word per pixel.
        if (Vector512.IsHardwareAccelerated)
        {
            // Four 512-bit float registers carry 16 RGBA pixels (64 floats) and produce 16 packed words.
            nuint groups = (source.Length - i).Vector512Count<float>();
            Vector512<float> zero = Vector512<float>.Zero;
            Vector512<float> one = Vector512<float>.One;
            Vector512<float> redMax = Vector512.Create((float)PackedFields<TPixel>.RedMask);
            Vector512<float> greenMax = Vector512.Create((float)PackedFields<TPixel>.GreenMask);
            Vector512<float> blueMax = Vector512.Create((float)PackedFields<TPixel>.BlueMask);
            Vector512<float> alphaMax = Vector512.Create((float)PackedFields<TPixel>.AlphaMask);

            for (nuint group = 0; group < groups; group++, i += Vector512<float>.Count)
            {
                // Each register holds four pixels. The load offset counts floats, so pixel i starts at 4 * i.
                nuint floatOffset = (nuint)i * 4;
                Vector512<float> row0 = TPreAlpha.Apply(Vector512.LoadUnsafe(ref input, floatOffset));
                Vector512<float> row1 = TPreAlpha.Apply(Vector512.LoadUnsafe(ref input, floatOffset + 16));
                Vector512<float> row2 = TPreAlpha.Apply(Vector512.LoadUnsafe(ref input, floatOffset + 32));
                Vector512<float> row3 = TPreAlpha.Apply(Vector512.LoadUnsafe(ref input, floatOffset + 48));

                // Each plane retains the input pixel order. Lane k of each register belongs to the same pixel.
                SimdUtils.Deinterleave4(row0, row1, row2, row3, out Vector512<float> r, out Vector512<float> g, out Vector512<float> b, out Vector512<float> a);

                // The first clamp maps NaN and negative values to zero. The second limit keeps the result within the field maximum.
                r = Vector512.Min(TCurve.Compress(ColorNumerics.ClampToFinite(r, zero, one)), one);
                g = Vector512.Min(TCurve.Compress(ColorNumerics.ClampToFinite(g, zero, one)), one);
                b = Vector512.Min(TCurve.Compress(ColorNumerics.ClampToFinite(b, zero, one)), one);

                // Each field rounds to the nearest integer with ties to even, as in MathF.Round.
                // The fields already fit their masks, so the shifts cannot overwrite adjacent fields.
                Vector512<uint> rInt = Vector512_.ConvertToInt32RoundToEven(r * redMax).AsUInt32();
                Vector512<uint> gInt = Vector512_.ConvertToInt32RoundToEven(g * greenMax).AsUInt32();
                Vector512<uint> bInt = Vector512_.ConvertToInt32RoundToEven(b * blueMax).AsUInt32();

                Vector512<uint> packed = (rInt << PackedFields<TPixel>.RedShift) |
                    (gInt << PackedFields<TPixel>.GreenShift) |
                    (bInt << PackedFields<TPixel>.BlueShift);

                if (PackedFields<TPixel>.HasAlpha)
                {
                    // Alpha uses a linear scale. A one-bit alpha already has the range 0 to 1.
                    a = ColorNumerics.ClampToFinite(a, zero, one);
                    Vector512<float> scaledA = PackedFields<TPixel>.AlphaMask == 1 ? a : a * alphaMax;
                    Vector512<uint> aInt = Vector512_.ConvertToInt32RoundToEven(scaledA).AsUInt32();
                    packed |= aInt << PackedFields<TPixel>.AlphaShift;
                }

                // Store 16 packed pixels sequentially (32 bytes for ushort formats, 64 bytes for uint formats).
                StorePacked(packed, ref output, (nuint)i);
            }
        }

        // The next loop processes each group of eight unread pixels.
        if (Vector256.IsHardwareAccelerated)
        {
            // Four 256-bit float registers carry 8 RGBA pixels (32 floats) and produce 8 packed words.
            nuint groups = (source.Length - i).Vector256Count<float>();
            Vector256<float> zero = Vector256<float>.Zero;
            Vector256<float> one = Vector256<float>.One;
            Vector256<float> redMax = Vector256.Create((float)PackedFields<TPixel>.RedMask);
            Vector256<float> greenMax = Vector256.Create((float)PackedFields<TPixel>.GreenMask);
            Vector256<float> blueMax = Vector256.Create((float)PackedFields<TPixel>.BlueMask);
            Vector256<float> alphaMax = Vector256.Create((float)PackedFields<TPixel>.AlphaMask);

            for (nuint group = 0; group < groups; group++, i += Vector256<float>.Count)
            {
                // Two RGBA pixels share each register. The alpha operation needs complete pixels before the split into planes.
                nuint floatOffset = (nuint)i * 4;
                Vector256<float> row0 = TPreAlpha.Apply(Vector256.LoadUnsafe(ref input, floatOffset));
                Vector256<float> row1 = TPreAlpha.Apply(Vector256.LoadUnsafe(ref input, floatOffset + 8));
                Vector256<float> row2 = TPreAlpha.Apply(Vector256.LoadUnsafe(ref input, floatOffset + 16));
                Vector256<float> row3 = TPreAlpha.Apply(Vector256.LoadUnsafe(ref input, floatOffset + 24));

                SimdUtils.Deinterleave4(row0, row1, row2, row3, out Vector256<float> r, out Vector256<float> g, out Vector256<float> b, out Vector256<float> a);

                // Only RGB uses the curve. Each lane combines the rounded fields for one pixel.
                r = Vector256.Min(TCurve.Compress(ColorNumerics.ClampToFinite(r, zero, one)), one);
                g = Vector256.Min(TCurve.Compress(ColorNumerics.ClampToFinite(g, zero, one)), one);
                b = Vector256.Min(TCurve.Compress(ColorNumerics.ClampToFinite(b, zero, one)), one);

                Vector256<uint> rInt = Vector256_.ConvertToInt32RoundToEven(r * redMax).AsUInt32();
                Vector256<uint> gInt = Vector256_.ConvertToInt32RoundToEven(g * greenMax).AsUInt32();
                Vector256<uint> bInt = Vector256_.ConvertToInt32RoundToEven(b * blueMax).AsUInt32();

                Vector256<uint> packed = (rInt << PackedFields<TPixel>.RedShift) |
                    (gInt << PackedFields<TPixel>.GreenShift) |
                    (bInt << PackedFields<TPixel>.BlueShift);

                if (PackedFields<TPixel>.HasAlpha)
                {
                    a = ColorNumerics.ClampToFinite(a, zero, one);
                    Vector256<float> scaledA = PackedFields<TPixel>.AlphaMask == 1 ? a : a * alphaMax;
                    Vector256<uint> aInt = Vector256_.ConvertToInt32RoundToEven(scaledA).AsUInt32();
                    packed |= aInt << PackedFields<TPixel>.AlphaShift;
                }

                // Store 8 packed pixels sequentially (16 bytes for ushort formats, 32 bytes for uint formats).
                StorePacked(packed, ref output, (nuint)i);
            }
        }

        // The next loop processes each group of four unread pixels.
        if (Vector128.IsHardwareAccelerated)
        {
            // Four 128-bit float registers carry 4 RGBA pixels (16 floats) and produce 4 packed words.
            nuint groups = (source.Length - i).Vector128Count<float>();
            Vector128<float> zero = Vector128<float>.Zero;
            Vector128<float> one = Vector128<float>.One;
            Vector128<float> redMax = Vector128.Create((float)PackedFields<TPixel>.RedMask);
            Vector128<float> greenMax = Vector128.Create((float)PackedFields<TPixel>.GreenMask);
            Vector128<float> blueMax = Vector128.Create((float)PackedFields<TPixel>.BlueMask);
            Vector128<float> alphaMax = Vector128.Create((float)PackedFields<TPixel>.AlphaMask);

            for (nuint group = 0; group < groups; group++, i += Vector128<float>.Count)
            {
                // Each register holds one RGBA pixel. The alpha operation needs complete pixels before the split into planes.
                nuint floatOffset = (nuint)i * 4;
                Vector128<float> row0 = TPreAlpha.Apply(Vector128.LoadUnsafe(ref input, floatOffset));
                Vector128<float> row1 = TPreAlpha.Apply(Vector128.LoadUnsafe(ref input, floatOffset + 4));
                Vector128<float> row2 = TPreAlpha.Apply(Vector128.LoadUnsafe(ref input, floatOffset + 8));
                Vector128<float> row3 = TPreAlpha.Apply(Vector128.LoadUnsafe(ref input, floatOffset + 12));

                SimdUtils.Deinterleave4(row0, row1, row2, row3, out Vector128<float> r, out Vector128<float> g, out Vector128<float> b, out Vector128<float> a);

                // Only RGB uses the curve. Each lane combines the rounded fields for one pixel.
                r = Vector128.Min(TCurve.Compress(ColorNumerics.ClampToFinite(r, zero, one)), one);
                g = Vector128.Min(TCurve.Compress(ColorNumerics.ClampToFinite(g, zero, one)), one);
                b = Vector128.Min(TCurve.Compress(ColorNumerics.ClampToFinite(b, zero, one)), one);

                Vector128<uint> rInt = Vector128_.ConvertToInt32RoundToEven(r * redMax).AsUInt32();
                Vector128<uint> gInt = Vector128_.ConvertToInt32RoundToEven(g * greenMax).AsUInt32();
                Vector128<uint> bInt = Vector128_.ConvertToInt32RoundToEven(b * blueMax).AsUInt32();

                Vector128<uint> packed = (rInt << PackedFields<TPixel>.RedShift) |
                    (gInt << PackedFields<TPixel>.GreenShift) |
                    (bInt << PackedFields<TPixel>.BlueShift);

                if (PackedFields<TPixel>.HasAlpha)
                {
                    a = ColorNumerics.ClampToFinite(a, zero, one);
                    Vector128<float> scaledA = PackedFields<TPixel>.AlphaMask == 1 ? a : a * alphaMax;
                    Vector128<uint> aInt = Vector128_.ConvertToInt32RoundToEven(scaledA).AsUInt32();
                    packed |= aInt << PackedFields<TPixel>.AlphaShift;
                }

                // Four pixels occupy eight bytes for a ushort format or sixteen bytes for a uint format.
                StorePacked(packed, ref output, (nuint)i);
            }
        }

        // The scalar packer processes the final one to three pixels. Without SIMD, the same loop handles the entire row.
        // Each call uses the same alpha operation, curve and midpoint rule as the vector groups.
        for (; i < source.Length; i++)
        {
            destination[i] = Pack<TPreAlpha, TCurve>(source[i]);
        }
    }
}
