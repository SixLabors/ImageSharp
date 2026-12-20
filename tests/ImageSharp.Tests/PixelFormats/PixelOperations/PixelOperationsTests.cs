// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.Common;
using SixLabors.ImageSharp.Tests.TestUtilities;
using Xunit.Sdk;

namespace SixLabors.ImageSharp.Tests.PixelFormats.PixelOperations;

[Trait("Category", "PixelFormats")]
public partial class PixelOperationsTests
{
    /// <summary>
    /// Checks unsigned sixteen-bit extraction and floating-pixel conversion across SIMD widths and scalar tails.
    /// </summary>
    [Fact]
    public void Unsigned16VectorConversionsMatchSinglePixels() => FeatureTestRunner.RunWithHwIntrinsicsFeature(
        AssertUnsigned16VectorConversions,
        HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks every unsigned sixteen-bit layout against its single-pixel conversion.
    /// </summary>
    private static void AssertUnsigned16VectorConversions()
    {
        AssertUnsigned16PixelConversions<Bgr48>();
        AssertUnsigned16PixelConversions<Bgra64>();
        AssertUnsigned16PixelConversions<Bgra64P>();
        AssertUnsigned16PixelConversions<Rgba64>();
        AssertUnsigned16PixelConversions<Rgba64P>();
        AssertUnsigned16PixelConversions<Rgb48>();
        AssertUnsigned16PixelConversions<L16>();
        AssertUnsigned16PixelConversions<La32>();
        AssertUnsigned16PixelConversions<Rg32>();
    }

    /// <summary>
    /// Checks all word values, alpha representations, incomplete vector groups and destination bounds.
    /// </summary>
    /// <typeparam name="TPixel">The unsigned sixteen-bit pixel format.</typeparam>
    private static void AssertUnsigned16PixelConversions<TPixel>()
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Small counts exercise empty input and tails after the 4-, 8- and 16-pixel SIMD groups.
        // The final count includes every possible ushort value, so normalization is checked over its complete input range.
        foreach (int count in new[] { 0, 1, 4, 8, 16, 17, 33, 65, ushort.MaxValue + 1 })
        {
            TPixel[] source = new TPixel[count];
            Span<ushort> words = MemoryMarshal.Cast<TPixel, ushort>(source.AsSpan());
            int components = Unsafe.SizeOf<TPixel>() / sizeof(ushort);

            for (int i = 0; i < count; i++)
            {
                // Visit every stored code in each component. The offset gives the channels different values while
                // preserving full-range coverage, including hidden color at zero alpha and nonzero associated output.
                for (int component = 0; component < components; component++)
                {
                    words[(i * components) + component] = unchecked((ushort)(i + component));
                }
            }

            Vector4 sentinel = new(2F, 3F, 4F, 5F);
            Vector4[] stored = Enumerable.Repeat(sentinel, count + 1).ToArray();
            Vector4[] straight = stored.ToArray();
            Vector4[] associated = stored.ToArray();
            RgbaVector[] floating = new RgbaVector[count];

            // The native and scaled vectors keep the stored alpha representation. Unsigned normalized storage has equal ranges.
            for (int i = 0; i < count; i++)
            {
                stored[i] = PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, source[i], PixelVectorRepresentation.Normalized);
                straight[i] = PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, source[i], PixelVectorRepresentation.Unassociated);
                associated[i] = PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, source[i], PixelVectorRepresentation.Associated);
                floating[i] = PixelOperations<RgbaVector>.Instance.FromVector4(
                    Configuration.Default,
                    straight[i],
                    PixelVectorRepresentation.UnassociatedNormalized);
            }

            PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;

            // TestOperation uses a tolerance for Vector4. These conversions must match the single-pixel arithmetic exactly.
            // Check the source and final destination element too, since neither may change.
            AssertUnsigned16Extraction(source, stored, (s, d) => operations.ToVector4(Configuration.Default, s, d, PixelVectorRepresentation.Native));
            AssertUnsigned16Extraction(source, stored, (s, d) => operations.ToVector4(Configuration.Default, s, d, PixelVectorRepresentation.Normalized));
            AssertUnsigned16Extraction(source, straight, (s, d) => operations.ToVector4(Configuration.Default, s, d, PixelVectorRepresentation.Unassociated));
            AssertUnsigned16Extraction(source, straight, (
                s,
                d) => operations.ToVector4(Configuration.Default, s, d, PixelVectorRepresentation.UnassociatedNormalized));

            AssertUnsigned16Extraction(source, associated, (s, d) => operations.ToVector4(Configuration.Default, s, d, PixelVectorRepresentation.Associated));
            AssertUnsigned16Extraction(source, associated, (
                s,
                d) => operations.ToVector4(Configuration.Default, s, d, PixelVectorRepresentation.AssociatedNormalized));

            // The generic floating-pixel path must use the same extraction without quantizing through an eight-bit pixel.
            PixelOperationsTests<RgbaVector>.TestOperation(
                source,
                floating,
                (s, d) => PixelOperations<RgbaVector>.Instance.From(Configuration.Default, s, d.GetSpan()));
        }
    }

    /// <summary>
    /// Checks exact vector output, destination bounds and source immutability for one bulk entry point.
    /// </summary>
    /// <typeparam name="TPixel">The unsigned sixteen-bit pixel format.</typeparam>
    /// <param name="source">The source pixels.</param>
    /// <param name="expected">The expected vectors, including the untouched final element.</param>
    /// <param name="convert">The bulk entry point.</param>
    private static void AssertUnsigned16Extraction<TPixel>(TPixel[] source, Vector4[] expected, Action<TPixel[], Vector4[]> convert)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel[] original = source.ToArray();
        Vector4[] actual = Enumerable.Repeat(expected[^1], expected.Length).ToArray();

        convert(source, actual);

        Assert.Equal(expected, actual);
        Assert.Equal(original, source);
    }

    /// <summary>
    /// Checks the order of component and luminance rounding for byte and word pixels.
    /// </summary>
    [Fact]
    public void LuminancePackingRoundsAtDestinationPrecision() => FeatureTestRunner.RunWithHwIntrinsicsFeature(
        AssertLuminancePacking,
        HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks clamping and midpoint rounding in SIMD groups and the scalar remainder.
    /// </summary>
    private static void AssertLuminancePacking()
    {
        // The first sample clamps to opaque red. Its luminance is 0.2126 of the maximum.
        // Red 2.5 rounds to 2 before the byte calculation. The word calculation retains 2.5.
        // The other two colors give BT.709 luminance values of 55.5 and 186.5. Both round to even.
        AssertLuminancePixelPacking<L8>(byte.MaxValue, [new(54), new(0), new(56), new(186)]);
        AssertLuminancePixelPacking<La16>(byte.MaxValue, [new(54, 255), new(0, 4), new(56, 2), new(186, 4)]);
        AssertLuminancePixelPacking<L16>(ushort.MaxValue, [new(13933), new(1), new(56), new(186)]);
        AssertLuminancePixelPacking<La32>(ushort.MaxValue, [new(13933, 65535), new(1, 4), new(56, 2), new(186, 4)]);
    }

    /// <summary>
    /// Checks single pixels and a row with groups of 16, 8 and 4 pixels and three final pixels.
    /// </summary>
    /// <typeparam name="TPixel">The luminance format.</typeparam>
    /// <param name="maximum">The largest stored component value.</param>
    /// <param name="expected">The expected pixels in sample order.</param>
    private static void AssertLuminancePixelPacking<TPixel>(float maximum, ReadOnlySpan<TPixel> expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Configuration configuration = new();
        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
        ReadOnlySpan<Vector4> samples =
        [
            new(float.MaxValue, float.NegativeInfinity, float.NaN, float.PositiveInfinity),
            new Vector4(2.5F, 0F, 0F, 3.5F) / maximum,
            new Vector4(57F, 44F, 165F, 2.5F) / maximum,
            new Vector4(89F, 212F, 221F, 3.5F) / maximum
        ];

        Vector4[] source = new Vector4[31];
        TPixel[] destination = new TPixel[source.Length];

        for (int i = 0; i < source.Length; i++)
        {
            source[i] = samples[i % samples.Length];
        }

        for (int i = 0; i < samples.Length; i++)
        {
            Assert.Equal(expected[i], operations.FromVector4(configuration, source[i], PixelVectorRepresentation.UnassociatedNormalized));
        }

        operations.FromVector4(configuration, source, destination, PixelVectorRepresentation.UnassociatedNormalized);

        for (int i = 0; i < destination.Length; i++)
        {
            Assert.Equal(expected[i % expected.Length], destination[i]);
        }
    }

    /// <summary>
    /// Checks RGB48, RGBA64 and associated RGBA64 packing, rounding, and destination bounds with every SIMD width and the scalar fallback.
    /// </summary>
    [Fact]
    public void Unsigned16VectorPackingMatchesSinglePixels() => FeatureTestRunner.RunWithHwIntrinsicsFeature(
        AssertUnsigned16VectorPacking,
        HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks the layouts that share unsigned 16-bit RGB packing.
    /// </summary>
    private static void AssertUnsigned16VectorPacking()
    {
        AssertUnsigned16PixelPacking<Rgb48>();
        AssertUnsigned16PixelPacking<Rgba64>();
        AssertUnsigned16PixelPacking<Rgba64P>();
    }

    /// <summary>
    /// Checks every quantization midpoint and the inputs that require finite bounds or alpha conversion.
    /// </summary>
    /// <typeparam name="TPixel">The unsigned 16-bit RGB or RGBA format.</typeparam>
    private static void AssertUnsigned16PixelPacking<TPixel>()
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Vector4[] boundaries =
        [
            new(float.NaN, float.NegativeInfinity, float.PositiveInfinity, float.NaN),
            new(-1F, 2F, -0F, float.PositiveInfinity),
            new(0.25F, 0.5F, 0.75F, 0F),
            new(0.25F, 0.5F, 0.75F, float.Epsilon),
            new(0.25F, 0.5F, 0.75F, -1F),
            new(0.25F, 0.5F, 0.75F, 2F),
            Vector4.Zero,
            Vector4.One
        ];

        // Counts surround the two-, four-, and eight-pixel packing groups. The largest count also has a scalar remainder.
        int fullRangeCount = ushort.MaxValue + 1 + (2 * boundaries.Length) + 1;

        foreach (int count in new[] { 0, 1, 2, 3, 4, 7, 8, 9, 15, 16, 17, 33, 257, fullRangeCount })
        {
            Vector4[] source = new Vector4[count];
            TPixel sentinel = PixelOperations<TPixel>.Instance.From(Configuration.Default, new Rgba32(13, 27, 39, 51));
            TPixel[] straight = Enumerable.Repeat(sentinel, count + 1).ToArray();
            TPixel[] associated = straight.ToArray();

            for (int i = 0; i < count; i++)
            {
                // Adjacent float values straddle each ushort rounding midpoint. Distinct channels also expose layout mistakes.
                float midpoint = (i - boundaries.Length + 0.5F) / ushort.MaxValue;
                source[i] = new Vector4(MathF.BitDecrement(midpoint), midpoint, MathF.BitIncrement(midpoint), (i % 17) / 16F);

                // Repeat special values at the end too, so long inputs test them after full vector groups.
                if (i < boundaries.Length || i >= count - boundaries.Length)
                {
                    source[i] = boundaries[i % boundaries.Length];
                }

                straight[i] = PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source[i], PixelVectorRepresentation.UnassociatedNormalized);
                associated[i] = PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source[i], PixelVectorRepresentation.AssociatedNormalized);
            }

            PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
            AssertUnsigned16Packing(source, straight, (s, d) => operations.FromVector4(Configuration.Default, s, d, PixelVectorRepresentation.Unassociated));
            AssertUnsigned16Packing(source, straight, (
                s,
                d) => operations.FromVector4(Configuration.Default, s, d, PixelVectorRepresentation.UnassociatedNormalized));

            AssertUnsigned16Packing(source, associated, (s, d) => operations.FromVector4(Configuration.Default, s, d, PixelVectorRepresentation.Associated));
            AssertUnsigned16Packing(source, associated, (
                s,
                d) => operations.FromVector4(Configuration.Default, s, d, PixelVectorRepresentation.AssociatedNormalized));
        }
    }

    /// <summary>
    /// Checks one destructive entry point with its own input copy and an untouched destination sentinel.
    /// </summary>
    /// <typeparam name="TPixel">The packed pixel format.</typeparam>
    /// <param name="source">The input vectors.</param>
    /// <param name="expected">The expected pixels and the final sentinel.</param>
    /// <param name="convert">The bulk entry point.</param>
    private static void AssertUnsigned16Packing<TPixel>(Vector4[] source, TPixel[] expected, Action<Vector4[], TPixel[]> convert)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel[] actual = Enumerable.Repeat(expected[^1], expected.Length).ToArray();

        // The API permits input mutation. A separate copy prevents one entry point from changing the next one's inputs.
        convert(source.ToArray(), actual);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [WithBlankImages(1, 1, PixelTypes.All)]
    public void GetGlobalInstance<T>(TestImageProvider<T> _)
        where T : unmanaged, IPixel<T> => Assert.NotNull(PixelOperations<T>.Instance);

    // Use the public channels of each tested format. A float cannot distinguish all stored
    // codes or keep every RGB to alpha ratio on the correct side of a rounding boundary.
    public partial class Rgba32_OperationsTests
    {
        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Rgba32 source)
            => (source.R, source.G, source.B, source.A, byte.MaxValue);

        /// <inheritdoc/>
        protected override Rgba32 FromAssociatedWords(Rgba64P source) => this.FromAssociatedBytes(source);
    }

    public partial class Argb32_OperationsTests
    {
        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Argb32 source)
            => (source.R, source.G, source.B, source.A, byte.MaxValue);

        /// <inheritdoc/>
        protected override Argb32 FromAssociatedWords(Rgba64P source) => this.FromAssociatedBytes(source);
    }

    public partial class Abgr32_OperationsTests
    {
        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Abgr32 source)
            => (source.R, source.G, source.B, source.A, byte.MaxValue);

        /// <inheritdoc/>
        protected override Abgr32 FromAssociatedWords(Rgba64P source) => this.FromAssociatedBytes(source);
    }

    public partial class Bgra32_OperationsTests
    {
        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Bgra32 source)
            => (source.R, source.G, source.B, source.A, byte.MaxValue);

        /// <inheritdoc/>
        protected override Bgra32 FromAssociatedWords(Rgba64P source) => this.FromAssociatedBytes(source);
    }

    public partial class Rgb24_OperationsTests
    {
        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Rgb24 source)
            => (source.R, source.G, source.B, byte.MaxValue, byte.MaxValue);

        /// <inheritdoc/>
        protected override Rgb24 FromAssociatedWords(Rgba64P source) => this.FromAssociatedBytes(source);
    }

    public partial class Bgr24_OperationsTests
    {
        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Bgr24 source)
            => (source.R, source.G, source.B, byte.MaxValue, byte.MaxValue);

        /// <inheritdoc/>
        protected override Bgr24 FromAssociatedWords(Rgba64P source) => this.FromAssociatedBytes(source);
    }

    public partial class Byte4_OperationsTests
    {
        /// <inheritdoc/>
        protected override Byte4 FromAssociatedWords(Rgba64P source) => this.FromAssociatedBytes(source);
    }

    public partial class Abgr32P_OperationsTests
    {
        /// <inheritdoc/>
        protected override Abgr32P FromAssociatedWords(Rgba64P source) => this.FromAssociatedBytes(source);

        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Abgr32P source)
            => (source.R, source.G, source.B, source.A, byte.MaxValue);
    }

    public partial class Argb32P_OperationsTests
    {
        /// <inheritdoc/>
        protected override Argb32P FromAssociatedWords(Rgba64P source) => this.FromAssociatedBytes(source);

        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Argb32P source)
            => (source.R, source.G, source.B, source.A, byte.MaxValue);
    }

    public partial class Bgra32P_OperationsTests
    {
        /// <inheritdoc/>
        protected override Bgra32P FromAssociatedWords(Rgba64P source) => this.FromAssociatedBytes(source);

        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Bgra32P source)
            => (source.R, source.G, source.B, source.A, byte.MaxValue);
    }

    public partial class Rgba32P_OperationsTests
    {
        /// <inheritdoc/>
        protected override Rgba32P FromAssociatedWords(Rgba64P source) => this.FromAssociatedBytes(source);

        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Rgba32P source)
            => (source.R, source.G, source.B, source.A, byte.MaxValue);
    }

    public partial class Bgra64P_OperationsTests
    {
        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Bgra64P source)
            => (source.R, source.G, source.B, source.A, ushort.MaxValue);

        /// <inheritdoc/>
        protected override Bgra64P FromAssociatedWords(Rgba64P source) => new(source.R, source.G, source.B, source.A);
    }

    public partial class Rgba64P_OperationsTests
    {
        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Rgba64P source)
            => (source.R, source.G, source.B, source.A, ushort.MaxValue);

        /// <inheritdoc/>
        protected override Rgba64P FromAssociatedWords(Rgba64P source) => source;
    }

    public partial class Rgba64_OperationsTests
    {
        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Rgba64 source)
            => (source.R, source.G, source.B, source.A, ushort.MaxValue);

        /// <inheritdoc/>
        protected override Rgba64 FromAssociatedWords(Rgba64P source) => StraightWords(source);
    }

    public partial class Bgra64_OperationsTests
    {
        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Bgra64 source)
            => (source.R, source.G, source.B, source.A, ushort.MaxValue);

        /// <inheritdoc/>
        protected override Bgra64 FromAssociatedWords(Rgba64P source)
        {
            Rgba64 value = StraightWords(source);
            return new Bgra64(value.R, value.G, value.B, value.A);
        }
    }

    public partial class Rgb48_OperationsTests
    {
        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Rgb48 source)
            => (source.R, source.G, source.B, ushort.MaxValue, ushort.MaxValue);

        /// <inheritdoc/>
        protected override Rgb48 FromAssociatedWords(Rgba64P source)
        {
            Rgba64 value = StraightWords(source);
            return new Rgb48(value.R, value.G, value.B);
        }
    }

    public partial class Bgr48_OperationsTests
    {
        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Bgr48 source)
            => (source.R, source.G, source.B, ushort.MaxValue, ushort.MaxValue);

        /// <inheritdoc/>
        protected override Bgr48 FromAssociatedWords(Rgba64P source)
        {
            Rgba64 value = StraightWords(source);
            return new Bgr48(value.R, value.G, value.B);
        }
    }

    public partial class Rg32_OperationsTests
    {
        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Rg32 source)
            => (source.PackedValue & ushort.MaxValue, source.PackedValue >> 16, 0, ushort.MaxValue, ushort.MaxValue);

        /// <inheritdoc/>
        protected override Rg32 FromAssociatedWords(Rgba64P source)
        {
            Rgba64 value = StraightWords(source);
            return new Rg32(value.R | ((uint)value.G << 16));
        }
    }

    public partial class L16_OperationsTests
    {
        /// <inheritdoc/>
        protected override L16 FromAssociatedWords(Rgba64P source) => new(Luminance(source.R, source.G, source.B, source.A));
    }

    public partial class La16_OperationsTests
    {
        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(La16 source)
            => (source.L, source.L, source.L, source.A, byte.MaxValue);
    }

    public partial class La32_OperationsTests
    {
        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(La32 source)
            => (source.L, source.L, source.L, source.A, ushort.MaxValue);

        /// <inheritdoc/>
        protected override La32 FromAssociatedWords(Rgba64P source) => new(Luminance(source.R, source.G, source.B, source.A), source.A);
    }

    public partial class Rgb96_OperationsTests
    {
        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Rgb96 source)
            => (source.R, source.G, source.B, uint.MaxValue, uint.MaxValue);

        /// <inheritdoc/>
        protected override Rgb96 FromAssociatedWords(Rgba64P source)
            => new(
                Straight(source.R, source.A, ushort.MaxValue, uint.MaxValue),
                Straight(source.G, source.A, ushort.MaxValue, uint.MaxValue),
                Straight(source.B, source.A, ushort.MaxValue, uint.MaxValue));
    }

    public partial class Rgba128_OperationsTests
    {
        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Rgba128 source)
            => (source.R, source.G, source.B, source.A, uint.MaxValue);

        /// <inheritdoc/>
        protected override Rgba128 FromAssociatedWords(Rgba64P source)
            => new(
                Straight(source.R, source.A, ushort.MaxValue, uint.MaxValue),
                Straight(source.G, source.A, ushort.MaxValue, uint.MaxValue),
                Straight(source.B, source.A, ushort.MaxValue, uint.MaxValue),
                source.A * 65537U);
    }

    public partial class Bgr565_OperationsTests
    {
        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Bgr565 source)
        {
            // The LCM of 31 and 63 is 1953. Each numerator keeps its original fraction.
            uint bits = source.PackedValue;
            return ((bits >> 11) * 63, ((bits >> 5) & 63) * 31, (bits & 31) * 63, 1953, 1953);
        }
    }

    public partial class Bgra5551_OperationsTests
    {
        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Bgra5551 source)
        {
            // The high bit selects transparent or opaque alpha.
            uint bits = source.PackedValue;
            return ((bits >> 10) & 31, (bits >> 5) & 31, bits & 31, (bits >> 15) * 31, 31);
        }
    }

    public partial class Bgra4444_OperationsTests
    {
        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Bgra4444 source)
        {
            // Each nibble stores one component, starting with blue in the low bits.
            uint bits = source.PackedValue;
            return ((bits >> 8) & 15, (bits >> 4) & 15, bits & 15, bits >> 12, 15);
        }
    }

    public partial class Rgba1010102_OperationsTests
    {
        /// <inheritdoc/>
        protected override (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(Rgba1010102 source)
        {
            // The four alpha levels have exact ten-bit equivalents because 1023 is divisible by three.
            uint bits = source.PackedValue;
            return (bits & 1023U, (bits >> 10) & 1023U, (bits >> 20) & 1023U, (bits >> 30) * 341U, 1023U);
        }
    }
}

public abstract class PixelOperationsTests<TPixel> : MeasureFixture
    where TPixel : unmanaged, IPixel<TPixel>
{
    public const string SkipProfilingBenchmarks =
#if true
        "Profiling benchmark - enable manually!";
#else
            null;
#endif

    protected PixelOperationsTests(ITestOutputHelper output)
        : base(output)
    {
    }

    public static TheoryData<int> ArraySizesData =>
        new()
        {
            0,
            1,
            2,
            7,
            16,
            512,
            513,
            514,
            515,
            516,
            517,
            518,
            519,
            520,
            521,
            522,
            523,
            524,
            525,
            526,
            527,
            528,
            1111
        };

    /// <summary>
    /// Checks that all four byte orders preserve the same channel values and alpha.
    /// </summary>
    [Fact]
    public void AssociatedPackedSingleConversionsPreserveChannels()
    {
        // Include zero, partial and opaque alpha. Distinct RGB values expose an incorrect channel order.
        ReadOnlySpan<Rgba32P> samples = [new(0, 0, 0, 0), new(1, 2, 3, 4), new(37, 73, 109, 151), new(211, 89, 173, 255)];

        foreach (Rgba32P sample in samples)
        {
            // Widen each byte to an exact word. This keeps the ratio of each channel to alpha.
            TPixel expected = this.FromAssociatedWords(new Rgba64P(
                (ushort)(sample.R * 257),
                (ushort)(sample.G * 257),
                (ushort)(sample.B * 257),
                (ushort)(sample.A * 257)));

            Assert.Equal(expected, PixelOperations<TPixel>.Instance.From(Configuration.Default, new Abgr32P(sample.R, sample.G, sample.B, sample.A)));
            Assert.Equal(expected, PixelOperations<TPixel>.Instance.From(Configuration.Default, new Argb32P(sample.R, sample.G, sample.B, sample.A)));
            Assert.Equal(expected, PixelOperations<TPixel>.Instance.From(Configuration.Default, new Bgra32P(sample.R, sample.G, sample.B, sample.A)));
            Assert.Equal(expected, PixelOperations<TPixel>.Instance.From(Configuration.Default, sample));

            Rgba32P expectedPacked = PixelOperations<Rgba32P>.Instance.FromVector4(
                Configuration.Default,
                PixelOperations<TPixel>.Instance.ToVector4(
                    Configuration.Default,
                    expected,
                    PixelVectorRepresentation.AssociatedNormalized),
                PixelVectorRepresentation.AssociatedNormalized);

            Assert.Equal(expectedPacked, PixelOperations<TPixel>.Instance.To<Rgba32P>(Configuration.Default, expected));
        }
    }

    /// <summary>
    /// Checks packed Abgr32P input against the single-pixel conversion for this destination format.
    /// </summary>
    /// <param name="count">The number of pixels.</param>
    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromAbgr32PBytes(int count)
    {
        byte[] source = CreateByteTestData(count * 4);
        TPixel[] expected = new TPixel[count];

        // The byte indices follow ABGR storage order; constructor arguments remain R, G, B and alpha.
        for (int i = 0; i < count; i++)
        {
            int offset = i * 4;
            expected[i] = PixelOperations<TPixel>.Instance.From(
                Configuration.Default, new Abgr32P(source[offset + 3], source[offset + 2], source[offset + 1], source[offset]));
        }

        TestOperation(source, expected, (s, d) => this.Operations.From(
            this.Configuration,
            MemoryMarshal.Cast<byte, Abgr32P>(s)[..count],
            d.GetSpan()));
    }

    /// <summary>
    /// Checks packed Abgr32P output against the single-pixel associated RGBA representation.
    /// </summary>
    /// <param name="count">The number of pixels.</param>
    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToAbgr32PBytes(int count)
    {
        TPixel[] source = CreatePixelTestData(count);
        byte[] expected = new byte[count * 4];

        // ToRgba32P applies the source format's alpha rules. Only channel order changes for the packed destination.
        for (int i = 0; i < count; i++)
        {
            int offset = i * 4;
            Rgba32P pixel = PixelOperations<TPixel>.Instance.To<Rgba32P>(Configuration.Default, source[i]);
            expected[offset] = pixel.A;
            expected[offset + 1] = pixel.B;
            expected[offset + 2] = pixel.G;
            expected[offset + 3] = pixel.R;
        }

        TestOperation(source, expected, (s, d) => this.Operations.To(
            this.Configuration,
            s.AsSpan(0, count),
            MemoryMarshal.Cast<byte, Abgr32P>(d.GetSpan())));
    }

    /// <summary>
    /// Checks packed Argb32P input against the single-pixel conversion for this destination format.
    /// </summary>
    /// <param name="count">The number of pixels.</param>
    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromArgb32PBytes(int count)
    {
        byte[] source = CreateByteTestData(count * 4);
        TPixel[] expected = new TPixel[count];

        // The byte indices follow ARGB storage order; constructor arguments remain R, G, B and alpha.
        for (int i = 0; i < count; i++)
        {
            int offset = i * 4;
            expected[i] = PixelOperations<TPixel>.Instance.From(
                Configuration.Default, new Argb32P(source[offset + 1], source[offset + 2], source[offset + 3], source[offset]));
        }

        TestOperation(source, expected, (s, d) => this.Operations.From(
            this.Configuration,
            MemoryMarshal.Cast<byte, Argb32P>(s)[..count],
            d.GetSpan()));
    }

    /// <summary>
    /// Checks packed Argb32P output against the single-pixel associated RGBA representation.
    /// </summary>
    /// <param name="count">The number of pixels.</param>
    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToArgb32PBytes(int count)
    {
        TPixel[] source = CreatePixelTestData(count);
        byte[] expected = new byte[count * 4];

        // ToRgba32P applies the source format's alpha rules. Only channel order changes for the packed destination.
        for (int i = 0; i < count; i++)
        {
            int offset = i * 4;
            Rgba32P pixel = PixelOperations<TPixel>.Instance.To<Rgba32P>(Configuration.Default, source[i]);
            expected[offset] = pixel.A;
            expected[offset + 1] = pixel.R;
            expected[offset + 2] = pixel.G;
            expected[offset + 3] = pixel.B;
        }

        TestOperation(source, expected, (s, d) => this.Operations.To(
            this.Configuration,
            s.AsSpan(0, count),
            MemoryMarshal.Cast<byte, Argb32P>(d.GetSpan())));
    }

    /// <summary>
    /// Checks packed Bgra32P input against the single-pixel conversion for this destination format.
    /// </summary>
    /// <param name="count">The number of pixels.</param>
    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromBgra32PBytes(int count)
    {
        byte[] source = CreateByteTestData(count * 4);
        TPixel[] expected = new TPixel[count];

        // The byte indices follow BGRA storage order; constructor arguments remain R, G, B and alpha.
        for (int i = 0; i < count; i++)
        {
            int offset = i * 4;
            expected[i] = PixelOperations<TPixel>.Instance.From(
                Configuration.Default, new Bgra32P(source[offset + 2], source[offset + 1], source[offset], source[offset + 3]));
        }

        TestOperation(source, expected, (s, d) => this.Operations.From(
            this.Configuration,
            MemoryMarshal.Cast<byte, Bgra32P>(s)[..count],
            d.GetSpan()));
    }

    /// <summary>
    /// Checks packed Bgra32P output against the single-pixel associated RGBA representation.
    /// </summary>
    /// <param name="count">The number of pixels.</param>
    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToBgra32PBytes(int count)
    {
        TPixel[] source = CreatePixelTestData(count);
        byte[] expected = new byte[count * 4];

        // ToRgba32P applies the source format's alpha rules. Only channel order changes for the packed destination.
        for (int i = 0; i < count; i++)
        {
            int offset = i * 4;
            Rgba32P pixel = PixelOperations<TPixel>.Instance.To<Rgba32P>(Configuration.Default, source[i]);
            expected[offset] = pixel.B;
            expected[offset + 1] = pixel.G;
            expected[offset + 2] = pixel.R;
            expected[offset + 3] = pixel.A;
        }

        TestOperation(source, expected, (s, d) => this.Operations.To(
            this.Configuration,
            s.AsSpan(0, count),
            MemoryMarshal.Cast<byte, Bgra32P>(d.GetSpan())));
    }

    /// <summary>
    /// Checks packed Rgba32P input against the single-pixel conversion for this destination format.
    /// </summary>
    /// <param name="count">The number of pixels.</param>
    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromRgba32PBytes(int count)
    {
        byte[] source = CreateByteTestData(count * 4);
        TPixel[] expected = new TPixel[count];

        // The byte indices follow RGBA storage order; constructor arguments remain R, G, B and alpha.
        for (int i = 0; i < count; i++)
        {
            int offset = i * 4;
            expected[i] = PixelOperations<TPixel>.Instance.From(
                Configuration.Default, new Rgba32P(source[offset], source[offset + 1], source[offset + 2], source[offset + 3]));
        }

        TestOperation(source, expected, (s, d) => this.Operations.From(
            this.Configuration,
            MemoryMarshal.Cast<byte, Rgba32P>(s)[..count],
            d.GetSpan()));
    }

    /// <summary>
    /// Checks packed Rgba32P output against the single-pixel associated RGBA representation.
    /// </summary>
    /// <param name="count">The number of pixels.</param>
    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToRgba32PBytes(int count)
    {
        TPixel[] source = CreatePixelTestData(count);
        byte[] expected = new byte[count * 4];

        // ToRgba32P applies the source format's alpha rules. Only channel order changes for the packed destination.
        for (int i = 0; i < count; i++)
        {
            int offset = i * 4;
            Rgba32P pixel = PixelOperations<TPixel>.Instance.To<Rgba32P>(Configuration.Default, source[i]);
            expected[offset] = pixel.R;
            expected[offset + 1] = pixel.G;
            expected[offset + 2] = pixel.B;
            expected[offset + 3] = pixel.A;
        }

        TestOperation(source, expected, (s, d) => this.Operations.To(
            this.Configuration,
            s.AsSpan(0, count),
            MemoryMarshal.Cast<byte, Rgba32P>(d.GetSpan())));
    }

    /// <summary>
    /// Checks the destination codes for associated words, including stored values above alpha.
    /// </summary>
    /// <param name="count">The number of pixels.</param>
    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromRgba64PBytes(int count)
    {
        byte[] source = CreateByteTestData(count * 8);
        ReadOnlySpan<Rgba64P> pixels = MemoryMarshal.Cast<byte, Rgba64P>(source);
        TPixel[] expected = new TPixel[count];

        for (int i = 0; i < count; i++)
        {
            expected[i] = this.FromAssociatedWords(pixels[i]);
        }

        TestOperation(source, expected, (s, d) => this.Operations.From(
            this.Configuration,
            MemoryMarshal.Cast<byte, Rgba64P>(s)[..count],
            d.GetSpan()));
    }

    /// <summary>
    /// Checks that RGB is associated with the alpha stored in the output words.
    /// </summary>
    /// <param name="count">The number of pixels.</param>
    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToRgba64PBytes(int count)
    {
        TPixel[] source = CreatePixelTestData(count);
        byte[] expected = new byte[count * 8];

        for (int i = 0; i < count; i++)
        {
            Rgba64P pixel = this.GetExpectedAssociatedWords(source[i]);
            MemoryMarshal.Write(expected.AsSpan(i * 8), in pixel);
        }

        TestOperation(source, expected, (s, d) => this.Operations.To(
            this.Configuration,
            s.AsSpan(0, count),
            MemoryMarshal.Cast<byte, Rgba64P>(d.GetSpan())));
    }

    protected Configuration Configuration => Configuration.Default;

    protected virtual PixelOperations<TPixel> Operations { get; } = PixelOperations<TPixel>.Instance;

    protected bool HasAssociatedAlpha => TPixel.GetPixelTypeInfo().AlphaRepresentation == PixelAlphaRepresentation.Associated;

    internal static TPixel[] CreateExpectedPixelData(Vector4[] source, RefAction<Vector4> vectorModifier = null)
    {
        TPixel[] expected = new TPixel[source.Length];

        for (int i = 0; i < expected.Length; i++)
        {
            Vector4 v = source[i];
            vectorModifier?.Invoke(ref v);

            expected[i] = PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, v, PixelVectorRepresentation.Native);
        }

        return expected;
    }

    internal static TPixel[] CreateScaledExpectedPixelData(Vector4[] source, RefAction<Vector4> vectorModifier = null)
    {
        TPixel[] expected = new TPixel[source.Length];

        for (int i = 0; i < expected.Length; i++)
        {
            Vector4 v = source[i];
            vectorModifier?.Invoke(ref v);

            expected[i] = PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, v, PixelVectorRepresentation.Normalized);
        }

        return expected;
    }

    [Fact]
    public void PixelTypeInfoHasCorrectBitsPerPixel()
    {
        int bits = TPixel.GetPixelTypeInfo().BitsPerPixel;
        Assert.Equal(Unsafe.SizeOf<TPixel>() * 8, bits);
    }

    [Fact]
    public void PixelAlphaRepresentation_DefinesPresenceOfAlphaChannel()
    {
        // We use 0 - 255 as we have pixel formats that store
        // the alpha component in less than 8 bits.
        const byte alpha = byte.MinValue;
        const byte noAlpha = byte.MaxValue;

        TPixel pixel = PixelOperations<TPixel>.Instance.From(Configuration.Default, new Rgba32(0, 0, 0, alpha));

        Rgba32 dest = PixelOperations<TPixel>.Instance.To<Rgba32>(Configuration.Default, pixel);

        bool hasAlpha = TPixel.GetPixelTypeInfo().AlphaRepresentation != PixelAlphaRepresentation.None;

        byte expectedAlpha = hasAlpha ? alpha : noAlpha;
        Assert.Equal(expectedAlpha, dest.A);
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromVector4(int count)
    {
        Vector4[] source = CreateVector4TestData(count);
        TPixel[] expected = CreateExpectedPixelData(source);

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.FromVector4(this.Configuration, s, d.GetSpan(), PixelVectorRepresentation.Native));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromNormalizedVector4(int count)
    {
        Vector4[] source = CreateVector4TestData(count);
        TPixel[] expected = CreateScaledExpectedPixelData(source);

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.FromVector4(this.Configuration, s, d.GetSpan(), PixelVectorRepresentation.Normalized));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromPremultipliedVector4(int count)
    {
        Vector4[] source = CreateVector4TestData(count);
        TPixel[] expected = new TPixel[count];

        for (int i = 0; i < source.Length; i++)
        {
            // Native W is not necessarily opacity. Use the per-pixel representation contract to create and consume associated-native vectors.
            TPixel pixel = PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source[i], PixelVectorRepresentation.Unassociated);
            source[i] = PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Associated);
            expected[i] = PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, source[i], PixelVectorRepresentation.Associated);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.FromVector4(this.Configuration, s, d.GetSpan(), PixelVectorRepresentation.Associated));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromPremultipliedNormalizedVector4(int count)
    {
        // The named API always receives associated vectors; straight destination formats unassociate them while packing.
        void SourceAction(ref Vector4 v) => v = Numerics.Premultiply(v.AsVector128()).AsVector4();

        void ExpectedAction(ref Vector4 v)
        {
            if (!this.HasAssociatedAlpha)
            {
                v = Numerics.UnPremultiply(v.AsVector128()).AsVector4();
            }
        }

        Vector4[] source = CreateVector4TestData(count, (ref Vector4 v) => SourceAction(ref v));
        TPixel[] expected = CreateScaledExpectedPixelData(source, (ref Vector4 v) => ExpectedAction(ref v));

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.FromVector4(this.Configuration, s, d.GetSpan(), PixelVectorRepresentation.AssociatedNormalized));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToVector4(int count)
    {
        TPixel[] source = CreatePixelTestData(count);
        Vector4[] expected = CreateExpectedVector4Data(source);

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.ToVector4(this.Configuration, s, d.GetSpan(), PixelVectorRepresentation.Native));
    }

    public static readonly TheoryData<IXunitSerializable> Generic_To_Data = new(
        new IXunitSerializable[]
        {
            new TestPixel<A8>(),
            new TestPixel<Abgr32>(),
            new TestPixel<Abgr32P>(),
            new TestPixel<Argb32>(),
            new TestPixel<Argb32P>(),
            new TestPixel<Bgr24>(),
            new TestPixel<Bgr565>(),
            new TestPixel<Bgra32>(),
            new TestPixel<Bgra32P>(),
            new TestPixel<Bgra4444>(),
            new TestPixel<Bgra5551>(),
            new TestPixel<Byte4>(),
            new TestPixel<HalfSingle>(),
            new TestPixel<HalfVector2>(),
            new TestPixel<HalfVector4>(),
            new TestPixel<HalfVector4P>(),
            new TestPixel<L16>(),
            new TestPixel<L8>(),
            new TestPixel<La16>(),
            new TestPixel<La32>(),
            new TestPixel<NormalizedByte2>(),
            new TestPixel<NormalizedByte4>(),
            new TestPixel<NormalizedByte4P>(),
            new TestPixel<NormalizedShort2>(),
            new TestPixel<NormalizedShort4>(),
            new TestPixel<Rg32>(),
            new TestPixel<Rgb24>(),
            new TestPixel<Rgb48>(),
            new TestPixel<Rgb96>(),
            new TestPixel<Rgba1010102>(),
            new TestPixel<Rgba128>(),
            new TestPixel<Rgba32>(),
            new TestPixel<Rgba32P>(),
            new TestPixel<Rgba64>(),
            new TestPixel<RgbaHalf>(),
            new TestPixel<RgbaHalfP>(),
            new TestPixel<RgbaVector>(),
            new TestPixel<RgbaVectorP>(),
            new TestPixel<Short2>(),
            new TestPixel<Short4>(),
        });

    // xUnit infers TDestPixel from the TestPixel<TDestPixel> value in each row.
    // The analyzer cannot infer a type argument from IXunitSerializable, so it reports that the types do not match.
    [Theory]
    [MemberData(nameof(Generic_To_Data))]
#pragma warning disable xUnit1039 // The type argument to theory data is not compatible with the type of the corresponding test method parameter
    public void Generic_To<TDestPixel>(TestPixel<TDestPixel> _)
#pragma warning restore xUnit1039 // The type argument to theory data is not compatible with the type of the corresponding test method parameter
        where TDestPixel : unmanaged, IPixel<TDestPixel>
    {
        const int count = 2134;
        TPixel[] source = CreatePixelTestData(count);
        TDestPixel[] expected = new TDestPixel[count];

        // These samples retain HDR and IEEE values in floating-point sources while bounded sources saturate at construction.
        Vector4[] boundaryValues =
        [
            new(0F, .4F, 1F, 1F),
            new(2.5F, -1F, .5F, 1F),
            new(float.NaN, float.NegativeInfinity, float.PositiveInfinity, 1F),
            new(-0F, 0F, 1F, 0F),
            new(1F, 1F, 1F, float.PositiveInfinity),
            new(0F, 0F, 0F, float.NaN)
        ];

        for (int i = 0; i < boundaryValues.Length; i++)
        {
            source[i] = PixelOperations<TPixel>.Instance.FromVector4(
                Configuration.Default,
                boundaryValues[i],
                PixelVectorRepresentation.UnassociatedNormalized);
        }

        if (this.HasAssociatedAlpha)
        {
            // Associated floating-point formats can store color with zero alpha; matching destinations must retain it.
            source[boundaryValues.Length] = PixelOperations<TPixel>.Instance.FromVector4(
                Configuration.Default,
                new Vector4(2F, -1F, .5F, 0F),
                PixelVectorRepresentation.AssociatedNormalized);
        }

        PixelConverterTests.ReferenceImplementations.To(source, expected);

        TestApproximatePixelOperation(source, expected, (s, d) => this.Operations.To(this.Configuration, s, d.GetSpan()));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToNormalizedVector4(int count)
    {
        TPixel[] source = CreateScaledPixelTestData(count);
        Vector4[] expected = CreateExpectedNormalizedVector4Data(source);

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.ToVector4(this.Configuration, s, d.GetSpan(), PixelVectorRepresentation.Normalized));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToPremultipliedVector4(int count)
    {
        TPixel[] source = CreatePixelTestData(count);
        Vector4[] expected = new Vector4[count];

        for (int i = 0; i < source.Length; i++)
        {
            // Association is defined by the pixel format because native W can be affine or integer-valued rather than normalized opacity.
            expected[i] = PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, source[i], PixelVectorRepresentation.Associated);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.ToVector4(this.Configuration, s, d.GetSpan(), PixelVectorRepresentation.Associated));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToPremultipliedNormalizedVector4(int count)
    {
        void SourceAction(ref Vector4 v)
        {
        }

        void ExpectedAction(ref Vector4 v)
        {
            if (!this.HasAssociatedAlpha)
            {
                v = Numerics.Premultiply(v.AsVector128()).AsVector4();
            }
        }

        TPixel[] source = CreateScaledPixelTestData(count, SourceAction);
        Vector4[] expected = CreateExpectedNormalizedVector4Data(source, ExpectedAction);

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.ToVector4(this.Configuration, s, d.GetSpan(), PixelVectorRepresentation.AssociatedNormalized));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromArgb32Bytes(int count)
    {
        byte[] source = CreateByteTestData(count * 4);
        TPixel[] expected = new TPixel[count];

        for (int i = 0; i < count; i++)
        {
            int i4 = i * 4;

            expected[i] = PixelOperations<TPixel>.Instance.From(
                Configuration.Default, new Argb32(source[i4 + 1], source[i4 + 2], source[i4 + 3], source[i4 + 0]));
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.From(this.Configuration, MemoryMarshal.Cast<byte, Argb32>(s)[..count], d.GetSpan()));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToArgb32Bytes(int count)
    {
        TPixel[] source = CreatePixelTestData(count);
        byte[] expected = new byte[count * 4];

        for (int i = 0; i < count; i++)
        {
            int i4 = i * 4;
            Argb32 argb = PixelOperations<Argb32>.Instance.FromVector4(
                Configuration.Default,
                ToUnassociatedNormalizedVector4(source[i]),
                PixelVectorRepresentation.Normalized);

            expected[i4] = argb.A;
            expected[i4 + 1] = argb.R;
            expected[i4 + 2] = argb.G;
            expected[i4 + 3] = argb.B;
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.To(this.Configuration, s.AsSpan(0, count), MemoryMarshal.Cast<byte, Argb32>(d.GetSpan())));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromBgr24Bytes(int count)
    {
        byte[] source = CreateByteTestData(count * 3);
        TPixel[] expected = new TPixel[count];

        for (int i = 0; i < count; i++)
        {
            int i3 = i * 3;

            expected[i] = PixelOperations<TPixel>.Instance.From(Configuration.Default, new Bgr24(source[i3 + 2], source[i3 + 1], source[i3]));
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.From(this.Configuration, MemoryMarshal.Cast<byte, Bgr24>(s)[..count], d.GetSpan()));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToBgr24Bytes(int count)
    {
        TPixel[] source = CreatePixelTestData(count);
        byte[] expected = new byte[count * 3];

        for (int i = 0; i < count; i++)
        {
            int i3 = i * 3;
            Bgr24 bgr = PixelOperations<Bgr24>.Instance.FromVector4(
                Configuration.Default,
                ToUnassociatedNormalizedVector4(source[i]),
                PixelVectorRepresentation.Normalized);

            expected[i3] = bgr.B;
            expected[i3 + 1] = bgr.G;
            expected[i3 + 2] = bgr.R;
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.To(this.Configuration, s.AsSpan(0, count), MemoryMarshal.Cast<byte, Bgr24>(d.GetSpan())));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromBgra32Bytes(int count)
    {
        byte[] source = CreateByteTestData(count * 4);
        TPixel[] expected = new TPixel[count];

        for (int i = 0; i < count; i++)
        {
            int i4 = i * 4;

            expected[i] = PixelOperations<TPixel>.Instance.From(
                Configuration.Default, new Bgra32(source[i4 + 2], source[i4 + 1], source[i4 + 0], source[i4 + 3]));
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.From(this.Configuration, MemoryMarshal.Cast<byte, Bgra32>(s)[..count], d.GetSpan()));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToBgra32Bytes(int count)
    {
        TPixel[] source = CreatePixelTestData(count);
        byte[] expected = new byte[count * 4];

        for (int i = 0; i < count; i++)
        {
            int i4 = i * 4;
            Bgra32 bgra = PixelOperations<Bgra32>.Instance.FromVector4(
                Configuration.Default,
                ToUnassociatedNormalizedVector4(source[i]),
                PixelVectorRepresentation.Normalized);

            expected[i4] = bgra.B;
            expected[i4 + 1] = bgra.G;
            expected[i4 + 2] = bgra.R;
            expected[i4 + 3] = bgra.A;
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.To(this.Configuration, s.AsSpan(0, count), MemoryMarshal.Cast<byte, Bgra32>(d.GetSpan())));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromAbgr32Bytes(int count)
    {
        byte[] source = CreateByteTestData(count * 4);
        TPixel[] expected = new TPixel[count];

        for (int i = 0; i < count; i++)
        {
            int i4 = i * 4;

            expected[i] = PixelOperations<TPixel>.Instance.From(
                Configuration.Default, new Abgr32(source[i4 + 3], source[i4 + 2], source[i4 + 1], source[i4 + 0]));
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.From(this.Configuration, MemoryMarshal.Cast<byte, Abgr32>(s)[..count], d.GetSpan()));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToAbgr32Bytes(int count)
    {
        TPixel[] source = CreatePixelTestData(count);
        byte[] expected = new byte[count * 4];

        for (int i = 0; i < count; i++)
        {
            int i4 = i * 4;
            Abgr32 abgr = PixelOperations<Abgr32>.Instance.FromVector4(
                Configuration.Default,
                ToUnassociatedNormalizedVector4(source[i]),
                PixelVectorRepresentation.Normalized);

            expected[i4] = abgr.A;
            expected[i4 + 1] = abgr.B;
            expected[i4 + 2] = abgr.G;
            expected[i4 + 3] = abgr.R;
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.To(this.Configuration, s.AsSpan(0, count), MemoryMarshal.Cast<byte, Abgr32>(d.GetSpan())));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromBgra5551Bytes(int count)
    {
        int size = Unsafe.SizeOf<Bgra5551>();
        byte[] source = CreateByteTestData(count * size);
        TPixel[] expected = new TPixel[count];

        for (int i = 0; i < count; i++)
        {
            int offset = i * size;

            Bgra5551 bgra = MemoryMarshal.Cast<byte, Bgra5551>(source.AsSpan().Slice(offset, size))[0];
            expected[i] = PixelOperations<TPixel>.Instance.From(Configuration.Default, bgra);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.From(this.Configuration, MemoryMarshal.Cast<byte, Bgra5551>(s)[..count], d.GetSpan()));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToBgra5551Bytes(int count)
    {
        int size = Unsafe.SizeOf<Bgra5551>();
        TPixel[] source = CreatePixelTestData(count);
        byte[] expected = new byte[count * size];

        for (int i = 0; i < count; i++)
        {
            int offset = i * size;
            Bgra5551 bgra = PixelOperations<Bgra5551>.Instance.FromVector4(
                Configuration.Default,
                ToUnassociatedNormalizedVector4(source[i]),
                PixelVectorRepresentation.Normalized);

            BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(offset), bgra.PackedValue);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.To(this.Configuration, s.AsSpan(0, count), MemoryMarshal.Cast<byte, Bgra5551>(d.GetSpan())));
    }

    /// <summary>
    /// The bulk conversion from Bgr565 bytes gives the pixels of the scalar conversion.
    /// </summary>
    /// <param name="count">The pixel count.</param>
    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromBgr565Bytes(int count)
    {
        int size = Unsafe.SizeOf<Bgr565>();
        byte[] source = CreateByteTestData(count * size);
        TPixel[] expected = new TPixel[count];

        for (int i = 0; i < count; i++)
        {
            int offset = i * size;

            Bgr565 bgr = MemoryMarshal.Cast<byte, Bgr565>(source.AsSpan().Slice(offset, size))[0];
            expected[i] = PixelOperations<TPixel>.Instance.From(Configuration.Default, bgr);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.From(this.Configuration, MemoryMarshal.Cast<byte, Bgr565>(s)[..count], d.GetSpan()));
    }

    /// <summary>
    /// The bulk conversion to Bgr565 bytes gives the bytes of the scalar conversion.
    /// </summary>
    /// <param name="count">The pixel count.</param>
    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToBgr565Bytes(int count)
    {
        int size = Unsafe.SizeOf<Bgr565>();
        TPixel[] source = CreatePixelTestData(count);
        byte[] expected = new byte[count * size];

        for (int i = 0; i < count; i++)
        {
            int offset = i * size;
            Bgr565 bgr = PixelOperations<Bgr565>.Instance.FromVector4(
                Configuration.Default,
                ToUnassociatedNormalizedVector4(source[i]),
                PixelVectorRepresentation.Normalized);

            BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(offset), bgr.PackedValue);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.To(this.Configuration, s.AsSpan(0, count), MemoryMarshal.Cast<byte, Bgr565>(d.GetSpan())));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromL8(int count)
    {
        byte[] sourceBytes = CreateByteTestData(count);
        L8[] source = [.. sourceBytes.Select(b => new L8(b))];
        TPixel[] expected = new TPixel[count];

        for (int i = 0; i < count; i++)
        {
            expected[i] = PixelOperations<TPixel>.Instance.From(Configuration.Default, source[i]);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.From(this.Configuration, s, d.GetSpan()));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToL8(int count)
    {
        TPixel[] source = CreatePixelTestData(count);
        L8[] expected = new L8[count];

        for (int i = 0; i < count; i++)
        {
            expected[i] = PixelOperations<L8>.Instance.FromVector4(
                Configuration.Default,
                ToUnassociatedNormalizedVector4(source[i]),
                PixelVectorRepresentation.Normalized);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.To(this.Configuration, s, d.GetSpan()));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromL16(int count)
    {
        L16[] source = [.. CreateVector4TestData(count).Select(
            v => PixelOperations<L16>.Instance.FromVector4(Configuration.Default, v, PixelVectorRepresentation.Native))];

        TPixel[] expected = new TPixel[count];

        for (int i = 0; i < count; i++)
        {
            expected[i] = PixelOperations<TPixel>.Instance.From(Configuration.Default, source[i]);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.From(this.Configuration, s, d.GetSpan()));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToL16(int count)
    {
        TPixel[] source = CreatePixelTestData(count);
        L16[] expected = new L16[count];

        for (int i = 0; i < count; i++)
        {
            expected[i] = new L16(this.GetExpectedLa32(source[i]).L);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.To(this.Configuration, s, d.GetSpan()));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromLa16Bytes(int count)
    {
        int size = Unsafe.SizeOf<La16>();
        byte[] source = CreateByteTestData(count * size);
        TPixel[] expected = new TPixel[count];

        for (int i = 0; i < count; i++)
        {
            int offset = i * size;

            La16 la = MemoryMarshal.Cast<byte, La16>(source.AsSpan().Slice(offset, size))[0];
            expected[i] = PixelOperations<TPixel>.Instance.From(Configuration.Default, la);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.From(this.Configuration, MemoryMarshal.Cast<byte, La16>(s)[..count], d.GetSpan()));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToLa16Bytes(int count)
    {
        int size = Unsafe.SizeOf<La16>();
        TPixel[] source = CreatePixelTestData(count);
        byte[] expected = new byte[count * size];

        for (int i = 0; i < count; i++)
        {
            int offset = i * size;
            La16 la = PixelOperations<La16>.Instance.FromVector4(
                Configuration.Default,
                ToUnassociatedNormalizedVector4(source[i]),
                PixelVectorRepresentation.Normalized);

            MemoryMarshal.Write(expected.AsSpan(offset), in la);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.To(this.Configuration, s.AsSpan(0, count), MemoryMarshal.Cast<byte, La16>(d.GetSpan())));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromLa32Bytes(int count)
    {
        int size = Unsafe.SizeOf<La32>();
        byte[] source = CreateByteTestData(count * size);
        TPixel[] expected = new TPixel[count];

        for (int i = 0; i < count; i++)
        {
            int offset = i * size;

            La32 la = MemoryMarshal.Cast<byte, La32>(source.AsSpan().Slice(offset, size))[0];
            expected[i] = PixelOperations<TPixel>.Instance.From(Configuration.Default, la);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.From(this.Configuration, MemoryMarshal.Cast<byte, La32>(s)[..count], d.GetSpan()));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToLa32Bytes(int count)
    {
        int size = Unsafe.SizeOf<La32>();
        TPixel[] source = CreatePixelTestData(count);
        byte[] expected = new byte[count * size];

        for (int i = 0; i < count; i++)
        {
            int offset = i * size;
            La32 la = this.GetExpectedLa32(source[i]);
            MemoryMarshal.Write(expected.AsSpan(offset), in la);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.To(this.Configuration, s.AsSpan(0, count), MemoryMarshal.Cast<byte, La32>(d.GetSpan())));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromRgb24Bytes(int count)
    {
        byte[] source = CreateByteTestData(count * 3);
        TPixel[] expected = new TPixel[count];

        for (int i = 0; i < count; i++)
        {
            int i3 = i * 3;

            expected[i] = PixelOperations<TPixel>.Instance.From(Configuration.Default, new Rgb24(source[i3 + 0], source[i3 + 1], source[i3 + 2]));
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.From(this.Configuration, MemoryMarshal.Cast<byte, Rgb24>(s)[..count], d.GetSpan()));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToRgb24Bytes(int count)
    {
        TPixel[] source = CreatePixelTestData(count);
        byte[] expected = new byte[count * 3];

        for (int i = 0; i < count; i++)
        {
            int i3 = i * 3;
            Rgb24 rgb = PixelOperations<Rgb24>.Instance.FromVector4(
                Configuration.Default,
                ToUnassociatedNormalizedVector4(source[i]),
                PixelVectorRepresentation.Normalized);

            expected[i3] = rgb.R;
            expected[i3 + 1] = rgb.G;
            expected[i3 + 2] = rgb.B;
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.To(this.Configuration, s.AsSpan(0, count), MemoryMarshal.Cast<byte, Rgb24>(d.GetSpan())));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromRgba32Bytes(int count)
    {
        byte[] source = CreateByteTestData(count * 4);
        TPixel[] expected = new TPixel[count];

        for (int i = 0; i < count; i++)
        {
            int i4 = i * 4;

            expected[i] = PixelOperations<TPixel>.Instance.From(
                Configuration.Default, new Rgba32(source[i4 + 0], source[i4 + 1], source[i4 + 2], source[i4 + 3]));
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.From(this.Configuration, MemoryMarshal.Cast<byte, Rgba32>(s)[..count], d.GetSpan()));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToRgba32Bytes(int count)
    {
        TPixel[] source = CreatePixelTestData(count);
        byte[] expected = new byte[count * 4];

        for (int i = 0; i < count; i++)
        {
            int i4 = i * 4;
            Rgba32 rgba = PixelOperations<Rgba32>.Instance.FromVector4(
                Configuration.Default,
                ToUnassociatedNormalizedVector4(source[i]),
                PixelVectorRepresentation.Normalized);

            expected[i4] = rgba.R;
            expected[i4 + 1] = rgba.G;
            expected[i4 + 2] = rgba.B;
            expected[i4 + 3] = rgba.A;
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.To(this.Configuration, s.AsSpan(0, count), MemoryMarshal.Cast<byte, Rgba32>(d.GetSpan())));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromRgb48Bytes(int count)
    {
        byte[] source = CreateByteTestData(count * 6);
        Span<byte> sourceSpan = source.AsSpan();
        TPixel[] expected = new TPixel[count];

        for (int i = 0; i < count; i++)
        {
            int i6 = i * 6;
            expected[i] = PixelOperations<TPixel>.Instance.From(Configuration.Default, MemoryMarshal.Cast<byte, Rgb48>(sourceSpan.Slice(i6, 6))[0]);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.From(this.Configuration, MemoryMarshal.Cast<byte, Rgb48>(s)[..count], d.GetSpan()));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToRgb48Bytes(int count)
    {
        TPixel[] source = CreatePixelTestData(count);
        byte[] expected = new byte[count * 6];

        for (int i = 0; i < count; i++)
        {
            int i6 = i * 6;
            Rgba64 rgba = this.GetExpectedRgba64(source[i]);
            Rgb48 rgb = new(rgba.R, rgba.G, rgba.B);
            MemoryMarshal.Write(expected.AsSpan(i6), in rgb);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.To(this.Configuration, s.AsSpan(0, count), MemoryMarshal.Cast<byte, Rgb48>(d.GetSpan())));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromRgba64Bytes(int count)
    {
        byte[] source = CreateByteTestData(count * 8);
        Span<byte> sourceSpan = source.AsSpan();
        TPixel[] expected = new TPixel[count];

        for (int i = 0; i < count; i++)
        {
            int i8 = i * 8;
            expected[i] = PixelOperations<TPixel>.Instance.From(Configuration.Default, MemoryMarshal.Cast<byte, Rgba64>(sourceSpan.Slice(i8, 8))[0]);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.From(this.Configuration, MemoryMarshal.Cast<byte, Rgba64>(s)[..count], d.GetSpan()));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToRgba64Bytes(int count)
    {
        TPixel[] source = CreatePixelTestData(count);
        byte[] expected = new byte[count * 8];

        for (int i = 0; i < count; i++)
        {
            int i8 = i * 8;
            Rgba64 rgba = this.GetExpectedRgba64(source[i]);
            MemoryMarshal.Write(expected.AsSpan(i8), in rgba);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.To(this.Configuration, s.AsSpan(0, count), MemoryMarshal.Cast<byte, Rgba64>(d.GetSpan())));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void PackFromRgbPlanes(int count)
    {
        // JPEG supplies encoded RGB bytes. The processing mode must not change the stored values.
        Configuration companded = this.Configuration.GetCompandingConfiguration(true);
        SimdUtilsTests.TestPackFromRgbPlanes<TPixel>(
            count,
            (r, g, b, actual) => ImageSharp.PixelFormats.Operations.PixelOperations.PackFromRgbPlanes(this.Configuration, r, g, b, actual));

        SimdUtilsTests.TestPackFromRgbPlanes<TPixel>(
            count,
            (r, g, b, actual) => ImageSharp.PixelFormats.Operations.PixelOperations.PackFromRgbPlanes(companded, r, g, b, actual));
    }

    public delegate void RefAction<T1>(ref T1 arg1);

    internal static Vector4[] CreateExpectedVector4Data(TPixel[] source, RefAction<Vector4> vectorModifier = null)
    {
        Vector4[] expected = new Vector4[source.Length];

        for (int i = 0; i < expected.Length; i++)
        {
            Vector4 v = PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, source[i], PixelVectorRepresentation.Native);

            vectorModifier?.Invoke(ref v);

            expected[i] = v;
        }

        return expected;
    }

    internal static Vector4[] CreateExpectedNormalizedVector4Data(TPixel[] source, RefAction<Vector4> vectorModifier = null)
    {
        Vector4[] expected = new Vector4[source.Length];

        for (int i = 0; i < expected.Length; i++)
        {
            Vector4 v = PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, source[i], PixelVectorRepresentation.Normalized);

            vectorModifier?.Invoke(ref v);

            expected[i] = v;
        }

        return expected;
    }

    /// <summary>
    /// Gets the stored unsigned components and their maximum when a float can change the rounded result.
    /// </summary>
    /// <param name="source">The stored pixel.</param>
    /// <returns>The component codes and maximum, or null when the vector conversion is sufficient.</returns>
    protected virtual (uint R, uint G, uint B, uint A, uint Max)? ReadCodes(TPixel source) => null;

    /// <summary>
    /// Converts associated words for the reference result. Integer destinations that need more
    /// precision or keep the original words supply their own expectation.
    /// </summary>
    /// <param name="source">The associated source words.</param>
    /// <returns>The expected destination pixel.</returns>
    protected virtual TPixel FromAssociatedWords(Rgba64P source)
    {
        PixelVectorRepresentation representation = this.HasAssociatedAlpha
            ? PixelVectorRepresentation.AssociatedNormalized
            : PixelVectorRepresentation.UnassociatedNormalized;

        Vector4 vector = PixelOperations<Rgba64P>.Instance.ToVector4(this.Configuration, source, representation);
        return this.Operations.FromVector4(this.Configuration, vector, representation);
    }

    /// <summary>
    /// Rounds the original word ratio to the final byte before building a vector.
    /// This keeps the expected byte on the correct side of a rounding boundary.
    /// </summary>
    /// <param name="source">The associated source words.</param>
    /// <returns>The expected pixel after rounding to byte precision.</returns>
    protected TPixel FromAssociatedBytes(Rgba64P source)
    {
        uint alpha = Straight(source.A, ushort.MaxValue, ushort.MaxValue, byte.MaxValue);
        uint maximum = this.HasAssociatedAlpha ? alpha : byte.MaxValue;
        Vector4 expected = new(
            Straight(source.R, source.A, ushort.MaxValue, maximum),
            Straight(source.G, source.A, ushort.MaxValue, maximum),
            Straight(source.B, source.A, ushort.MaxValue, maximum),
            alpha);

        return this.Operations.FromVector4WithoutCompanding(this.Configuration, expected / byte.MaxValue, PixelVectorRepresentation.Normalized);
    }

    /// <summary>
    /// Scales the exact ratio of two stored codes. At zero alpha the stored RGB is straight.
    /// </summary>
    /// <param name="code">The stored component.</param>
    /// <param name="alpha">The stored alpha.</param>
    /// <param name="maximum">The full source range.</param>
    /// <param name="destination">The largest destination code.</param>
    /// <returns>The rounded component in the destination range.</returns>
    protected static uint Straight(uint code, uint alpha, uint maximum, uint destination)
    {
        uint range = alpha == 0 ? maximum : alpha;
        return (uint)decimal.Round((decimal)Math.Min(code, range) * destination / range);
    }

    /// <summary>
    /// Calculates straight words directly from the original associated words.
    /// </summary>
    /// <param name="source">The associated source words.</param>
    /// <returns>The straight colors and original alpha.</returns>
    protected static Rgba64 StraightWords(Rgba64P source)
        => new(
            (ushort)Straight(source.R, source.A, ushort.MaxValue, ushort.MaxValue),
            (ushort)Straight(source.G, source.A, ushort.MaxValue, ushort.MaxValue),
            (ushort)Straight(source.B, source.A, ushort.MaxValue, ushort.MaxValue),
            source.A);

    /// <summary>
    /// Applies BT.709 weights to the original components. Round only the final luminance.
    /// </summary>
    /// <param name="r">The red code.</param>
    /// <param name="g">The green code.</param>
    /// <param name="b">The blue code.</param>
    /// <param name="range">The color range, or zero for straight words at zero alpha.</param>
    /// <returns>The expected 16-bit luminance.</returns>
    protected static ushort Luminance(uint r, uint g, uint b, uint range)
    {
        range = range == 0 ? ushort.MaxValue : range;
        decimal sum = (0.2126M * Math.Min(r, range)) + (0.7152M * Math.Min(g, range)) + (0.0722M * Math.Min(b, range));
        return (ushort)decimal.Round(sum * ushort.MaxValue / range);
    }

    /// <summary>
    /// Gets the expected luminance and alpha without rounding the straight RGB first.
    /// </summary>
    private La32 GetExpectedLa32(TPixel source)
    {
        if (this.ReadCodes(source) is { } c)
        {
            uint range = this.HasAssociatedAlpha && c.A != 0 ? c.A : c.Max;
            return new La32(Luminance(c.R, c.G, c.B, range), (ushort)Straight(c.A, c.Max, c.Max, ushort.MaxValue));
        }

        return PixelOperations<La32>.Instance.FromVector4(this.Configuration, ToUnassociatedNormalizedVector4(source), PixelVectorRepresentation.Normalized);
    }

    /// <summary>
    /// Gets the expected associated words. Straight RGB uses the rounded destination alpha.
    /// A change in precision bounds associated RGB to alpha. A word copy keeps all stored bits.
    /// </summary>
    private Rgba64P GetExpectedAssociatedWords(TPixel source)
    {
        if (this.ReadCodes(source) is { } c)
        {
            ushort alpha = (ushort)decimal.Round((decimal)c.A * ushort.MaxValue / c.Max);
            uint scale = this.HasAssociatedAlpha ? ushort.MaxValue : alpha;
            uint limit = this.HasAssociatedAlpha && c.Max != ushort.MaxValue ? c.A : c.Max;
            return new Rgba64P(
                (ushort)decimal.Round((decimal)Math.Min(c.R, limit) * scale / c.Max),
                (ushort)decimal.Round((decimal)Math.Min(c.G, limit) * scale / c.Max),
                (ushort)decimal.Round((decimal)Math.Min(c.B, limit) * scale / c.Max),
                alpha);
        }

        PixelVectorRepresentation representation = this.HasAssociatedAlpha
            ? PixelVectorRepresentation.AssociatedNormalized
            : PixelVectorRepresentation.UnassociatedNormalized;

        Vector4 vector = this.Operations.ToVector4(this.Configuration, source, representation);
        return PixelOperations<Rgba64P>.Instance.FromVector4(this.Configuration, vector, representation);
    }

    /// <summary>
    /// Gets the expected 16-bit components for RGB and RGBA byte exports.
    /// </summary>
    /// <param name="source">The source pixel.</param>
    /// <returns>The expected straight color with opaque alpha for RGB pixels.</returns>
    private Rgba64 GetExpectedRgba64(TPixel source)
    {
        if (this.ReadCodes(source) is { } c)
        {
            uint range = this.HasAssociatedAlpha ? c.A : c.Max;
            return new Rgba64(
                (ushort)Straight(c.R, range, c.Max, ushort.MaxValue),
                (ushort)Straight(c.G, range, c.Max, ushort.MaxValue),
                (ushort)Straight(c.B, range, c.Max, ushort.MaxValue),
                (ushort)Straight(c.A, c.Max, c.Max, ushort.MaxValue));
        }

        return PixelOperations<Rgba64>.Instance.FromVector4(this.Configuration, ToUnassociatedNormalizedVector4(source), PixelVectorRepresentation.Normalized);
    }

    // The scalar conversion boundary owns representation-specific rounding. Byte-export tests compare each bulk operation with that scalar result.
    private static Vector4 ToUnassociatedNormalizedVector4(TPixel source)
        => PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, source, PixelVectorRepresentation.UnassociatedNormalized);

    internal static void TestOperation<TSource, TDest>(
        TSource[] source,
        TDest[] expected,
        Action<TSource[], IMemoryOwner<TDest>> action)
        where TSource : struct
        where TDest : struct
    {
        using TestBuffers<TSource, TDest> buffers = new(source, expected);
        action(buffers.SourceBuffer, buffers.ActualDestBuffer);
        buffers.Verify();
    }

    /// <summary>
    /// Runs a pixel-to-pixel conversion and compares results within pixel quantization tolerance.
    /// </summary>
    /// <typeparam name="TSource">The source pixel type.</typeparam>
    /// <typeparam name="TDest">The destination pixel type.</typeparam>
    /// <param name="source">The source pixel buffer.</param>
    /// <param name="expected">The expected destination pixel buffer.</param>
    /// <param name="action">The bulk conversion delegate under test.</param>
    private static void TestApproximatePixelOperation<TSource, TDest>(
        TSource[] source,
        TDest[] expected,
        Action<TSource[], IMemoryOwner<TDest>> action)
        where TSource : struct
        where TDest : unmanaged, IPixel<TDest>
    {
        using TestBuffers<TSource, TDest> buffers = new(source, expected);
        action(buffers.SourceBuffer, buffers.ActualDestBuffer);
        buffers.VerifyApproximatePixel<TDest>();
    }

    internal static Vector4[] CreateVector4TestData(int length, RefAction<Vector4> vectorModifier = null)
    {
        Vector4[] result = new Vector4[length];
        Random rnd = new(42); // Deterministic random values

        for (int i = 0; i < result.Length; i++)
        {
            Vector4 v = GetScaledVector(rnd);
            vectorModifier?.Invoke(ref v);

            result[i] = v;
        }

        return result;
    }

    internal static TPixel[] CreatePixelTestData(int length, RefAction<Vector4> vectorModifier = null)
    {
        TPixel[] result = new TPixel[length];

        Random rnd = new(42); // Deterministic random values

        for (int i = 0; i < result.Length; i++)
        {
            Vector4 v = GetScaledVector(rnd);

            vectorModifier?.Invoke(ref v);

            result[i] = PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, v, PixelVectorRepresentation.Native);
        }

        return result;
    }

    internal static TPixel[] CreateScaledPixelTestData(int length, RefAction<Vector4> vectorModifier = null)
    {
        TPixel[] result = new TPixel[length];

        Random rnd = new(42); // Deterministic random values

        for (int i = 0; i < result.Length; i++)
        {
            Vector4 v = GetScaledVector(rnd);

            vectorModifier?.Invoke(ref v);

            result[i] = PixelOperations<TPixel>.Instance.FromVector4(Configuration.Default, v, PixelVectorRepresentation.Normalized);
        }

        return result;
    }

    internal static byte[] CreateByteTestData(int length, int seed = 42)
    {
        byte[] result = new byte[length];
        Random rnd = new(seed); // Deterministic random values

        for (int i = 0; i < result.Length; i++)
        {
            result[i] = (byte)rnd.Next(255);
        }

        return result;
    }

    internal static Vector4 GetScaledVector(Random rnd)
        => new((float)rnd.NextDouble(), (float)rnd.NextDouble(), (float)rnd.NextDouble(), (float)rnd.NextDouble());

    private class TestBuffers<TSource, TDest> : IDisposable
        where TSource : struct
        where TDest : struct
    {
        public TSource[] SourceBuffer { get; }

        public IMemoryOwner<TDest> ActualDestBuffer { get; }

        public TDest[] ExpectedDestBuffer { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="TestBuffers{TSource, TDest}"/> class.
        /// </summary>
        /// <param name="source">The pixels to convert.</param>
        /// <param name="expectedDest">The expected destination pixels.</param>
        public TestBuffers(TSource[] source, TDest[] expectedDest)
        {
            this.SourceBuffer = source;
            this.ExpectedDestBuffer = expectedDest;
            this.ActualDestBuffer = Configuration.Default.MemoryAllocator.Allocate<TDest>(expectedDest.Length);
        }

        public void Dispose() => this.ActualDestBuffer.Dispose();

        public void Verify()
        {
            int count = this.ExpectedDestBuffer.Length;

            if (typeof(TDest) == typeof(Vector4))
            {
                Span<Vector4> expected = MemoryMarshal.Cast<TDest, Vector4>(this.ExpectedDestBuffer.AsSpan());
                Span<Vector4> actual = MemoryMarshal.Cast<TDest, Vector4>(this.ActualDestBuffer.GetSpan());
                ApproximateFloatComparer comparer = new(0.0001F);

                for (int i = 0; i < count; i++)
                {
                    Assert.Equal(expected[i], actual[i], comparer);
                }
            }
            else
            {
                Span<TDest> expected = this.ExpectedDestBuffer.AsSpan();
                Span<TDest> actual = this.ActualDestBuffer.GetSpan();

                for (int i = 0; i < count; i++)
                {
                    Assert.Equal(expected[i], actual[i]);
                }
            }
        }

        /// <summary>
        /// Compares expected and actual pixel buffers within pixel quantization tolerance.
        /// </summary>
        /// <typeparam name="TDestPixel">The destination pixel type matching <typeparamref name="TDest"/>.</typeparam>
        public void VerifyApproximatePixel<TDestPixel>()
            where TDestPixel : unmanaged, IPixel<TDestPixel>
        {
            int count = this.ExpectedDestBuffer.Length;
            Span<TDestPixel> expected = MemoryMarshal.Cast<TDest, TDestPixel>(this.ExpectedDestBuffer.AsSpan());
            Span<TDestPixel> actual = MemoryMarshal.Cast<TDest, TDestPixel>(this.ActualDestBuffer.GetSpan());

            if (IsComplexPixel())
            {
                ApproximateFloatComparer comparer = new(0.0001F);

                for (int i = 0; i < count; i++)
                {
                    Assert.Equal(
                        PixelOperations<TDestPixel>.Instance.ToVector4(Configuration.Default, expected[i], PixelVectorRepresentation.Normalized),
                        PixelOperations<TDestPixel>.Instance.ToVector4(Configuration.Default, actual[i], PixelVectorRepresentation.Normalized),
                        comparer);
                }
            }
            else
            {
                // SIMD and scalar conversion can select adjacent packed values at a quantization boundary.
                int tolerance = Unsafe.SizeOf<TDestPixel>() <= sizeof(ushort) ? 17 : 1;

                for (int i = 0; i < count; i++)
                {
                    Rgba32 expectedPixel = PixelOperations<TDestPixel>.Instance.To<Rgba32>(Configuration.Default, expected[i]);
                    Rgba32 actualPixel = PixelOperations<TDestPixel>.Instance.To<Rgba32>(Configuration.Default, actual[i]);
                    Assert.InRange(Math.Abs(expectedPixel.R - actualPixel.R), 0, tolerance);
                    Assert.InRange(Math.Abs(expectedPixel.G - actualPixel.G), 0, tolerance);
                    Assert.InRange(Math.Abs(expectedPixel.B - actualPixel.B), 0, tolerance);
                    Assert.InRange(Math.Abs(expectedPixel.A - actualPixel.A), 0, tolerance);
                }
            }
        }

        // TODO: Figure out a means to use PixelTypeInfo here.
        private static bool IsComplexPixel() => default(TDest) switch
        {
            HalfSingle or HalfVector2 or L16 or La32 or NormalizedShort2 or Rg32 or Short2 => true,
            _ => Unsafe.SizeOf<TDest>() > sizeof(int),
        };
    }
}
