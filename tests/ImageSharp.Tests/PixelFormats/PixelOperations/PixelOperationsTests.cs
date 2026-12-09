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
                stored[i] = source[i].ToScaledVector4();
                straight[i] = source[i].ToUnassociatedVector4();
                associated[i] = source[i].ToAssociatedVector4();
                floating[i] = RgbaVector.FromUnassociatedScaledVector4(straight[i]);
            }

            PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;

            // TestOperation uses a tolerance for Vector4. These conversions must match the single-pixel arithmetic exactly.
            // Check the source and final destination element too, since neither may change.
            AssertUnsigned16Extraction(source, stored, (s, d) => operations.ToVector4(Configuration.Default, s, d));
            AssertUnsigned16Extraction(source, stored, (s, d) => operations.ToScaledVector4(Configuration.Default, s, d));
            AssertUnsigned16Extraction(source, straight, (s, d) => operations.ToUnassociatedVector4(Configuration.Default, s, d));
            AssertUnsigned16Extraction(source, straight, (s, d) => operations.ToUnassociatedScaledVector4(Configuration.Default, s, d));

            AssertUnsigned16Extraction(source, associated, (s, d) => operations.ToAssociatedVector4(Configuration.Default, s, d));
            AssertUnsigned16Extraction(source, associated, (s, d) => operations.ToAssociatedScaledVector4(Configuration.Default, s, d));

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
            TPixel sentinel = TPixel.FromRgba32(new Rgba32(13, 27, 39, 51));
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

                straight[i] = TPixel.FromUnassociatedScaledVector4(source[i]);
                associated[i] = TPixel.FromAssociatedScaledVector4(source[i]);
            }

            PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
            AssertUnsigned16Packing(source, straight, (s, d) => operations.FromUnassociatedVector4Destructive(Configuration.Default, s, d));
            AssertUnsigned16Packing(source, straight, (s, d) => operations.FromUnassociatedScaledVector4Destructive(Configuration.Default, s, d));
            AssertUnsigned16Packing(source, associated, (s, d) => operations.FromAssociatedVector4Destructive(Configuration.Default, s, d));
            AssertUnsigned16Packing(source, associated, (s, d) => operations.FromAssociatedScaledVector4Destructive(Configuration.Default, s, d));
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

    /// <summary>
    /// Exercises the shared pixel operations for 32-bit unsigned three-component storage.
    /// </summary>
    public sealed class Rgb96_OperationsTests : PixelOperationsTests<Rgb96>
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="Rgb96_OperationsTests"/> class.
        /// </summary>
        /// <param name="output">The test output.</param>
        public Rgb96_OperationsTests(ITestOutputHelper output)
            : base(output)
        {
        }
    }

    /// <summary>
    /// Exercises the shared pixel operations for 32-bit unsigned four-component storage.
    /// </summary>
    public sealed class Rgba128_OperationsTests : PixelOperationsTests<Rgba128>
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="Rgba128_OperationsTests"/> class.
        /// </summary>
        /// <param name="output">The test output.</param>
        public Rgba128_OperationsTests(ITestOutputHelper output)
            : base(output)
        {
        }
    }

    /// <summary>
    /// Exercises the shared pixel operations for associated floating-point storage.
    /// </summary>
    public sealed class RgbaVectorP_OperationsTests : PixelOperationsTests<RgbaVectorP>
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="RgbaVectorP_OperationsTests"/> class.
        /// </summary>
        /// <param name="output">The test output.</param>
        public RgbaVectorP_OperationsTests(ITestOutputHelper output)
            : base(output)
        {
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
    /// Checks that the associated packed conversions follow the alpha representation of the destination.
    /// A straight destination receives the straight vector of the source. The source divides its stored byte magnitudes
    /// by its alpha byte one time, so each component rounds one time.
    /// An associated destination receives the associated vector of the source.
    /// </summary>
    [Fact]
    public void AssociatedPackedSingleConversionsMatchVectorContract()
    {
        // Include zero, partial and opaque alpha. Distinct RGB values expose an incorrect channel order.
        ReadOnlySpan<Rgba32P> samples = [new(0, 0, 0, 0), new(1, 2, 3, 4), new(37, 73, 109, 151), new(211, 89, 173, 255)];
        bool associatedDestination = TPixel.GetPixelTypeInfo().AlphaRepresentation == PixelAlphaRepresentation.Associated;

        foreach (Rgba32P sample in samples)
        {
            TPixel expected = associatedDestination
                ? TPixel.FromAssociatedScaledVector4(sample.ToAssociatedScaledVector4())
                : TPixel.FromUnassociatedScaledVector4(sample.ToUnassociatedScaledVector4());
            Assert.Equal(expected, TPixel.FromAbgr32P(new Abgr32P(sample.R, sample.G, sample.B, sample.A)));
            Assert.Equal(expected, TPixel.FromArgb32P(new Argb32P(sample.R, sample.G, sample.B, sample.A)));
            Assert.Equal(expected, TPixel.FromBgra32P(new Bgra32P(sample.R, sample.G, sample.B, sample.A)));
            Assert.Equal(expected, TPixel.FromRgba32P(sample));

            Rgba32P expectedPacked = Rgba32P.FromAssociatedScaledVector4(expected.ToAssociatedScaledVector4());
            Assert.Equal(expectedPacked, expected.ToRgba32P());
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
            expected[i] = TPixel.FromAbgr32P(new Abgr32P(source[offset + 3], source[offset + 2], source[offset + 1], source[offset]));
        }

        TestOperation(source, expected, (s, d) => this.Operations.FromAbgr32PBytes(this.Configuration, s, d.GetSpan(), count));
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
            Rgba32P pixel = source[i].ToRgba32P();
            expected[offset] = pixel.A;
            expected[offset + 1] = pixel.B;
            expected[offset + 2] = pixel.G;
            expected[offset + 3] = pixel.R;
        }

        TestOperation(source, expected, (s, d) => this.Operations.ToAbgr32PBytes(this.Configuration, s, d.GetSpan(), count));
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
            expected[i] = TPixel.FromArgb32P(new Argb32P(source[offset + 1], source[offset + 2], source[offset + 3], source[offset]));
        }

        TestOperation(source, expected, (s, d) => this.Operations.FromArgb32PBytes(this.Configuration, s, d.GetSpan(), count));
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
            Rgba32P pixel = source[i].ToRgba32P();
            expected[offset] = pixel.A;
            expected[offset + 1] = pixel.R;
            expected[offset + 2] = pixel.G;
            expected[offset + 3] = pixel.B;
        }

        TestOperation(source, expected, (s, d) => this.Operations.ToArgb32PBytes(this.Configuration, s, d.GetSpan(), count));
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
            expected[i] = TPixel.FromBgra32P(new Bgra32P(source[offset + 2], source[offset + 1], source[offset], source[offset + 3]));
        }

        TestOperation(source, expected, (s, d) => this.Operations.FromBgra32PBytes(this.Configuration, s, d.GetSpan(), count));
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
            Rgba32P pixel = source[i].ToRgba32P();
            expected[offset] = pixel.B;
            expected[offset + 1] = pixel.G;
            expected[offset + 2] = pixel.R;
            expected[offset + 3] = pixel.A;
        }

        TestOperation(source, expected, (s, d) => this.Operations.ToBgra32PBytes(this.Configuration, s, d.GetSpan(), count));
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
            expected[i] = TPixel.FromRgba32P(new Rgba32P(source[offset], source[offset + 1], source[offset + 2], source[offset + 3]));
        }

        TestOperation(source, expected, (s, d) => this.Operations.FromRgba32PBytes(this.Configuration, s, d.GetSpan(), count));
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
            Rgba32P pixel = source[i].ToRgba32P();
            expected[offset] = pixel.R;
            expected[offset + 1] = pixel.G;
            expected[offset + 2] = pixel.B;
            expected[offset + 3] = pixel.A;
        }

        TestOperation(source, expected, (s, d) => this.Operations.ToRgba32PBytes(this.Configuration, s, d.GetSpan(), count));
    }

    /// <summary>
    /// Checks packed Rgba64P input against the vector form that matches the alpha representation of the destination.
    /// </summary>
    /// <param name="count">The number of pixels.</param>
    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromRgba64PBytes(int count)
    {
        byte[] source = CreateByteTestData(count * 8);
        ReadOnlySpan<Rgba64P> pixels = MemoryMarshal.Cast<byte, Rgba64P>(source);
        TPixel[] expected = new TPixel[count];
        bool associatedDestination = TPixel.GetPixelTypeInfo().AlphaRepresentation == PixelAlphaRepresentation.Associated;

        // An associated destination receives the stored associated vector. A straight destination receives the straight vector.
        // Random bytes include color above alpha, so the test also covers inputs that are not valid associated colors.
        // A conversion to the same pixel format is a copy, so an Rgba64P destination keeps every stored word.
        for (int i = 0; i < count; i++)
        {
            if (typeof(TPixel) == typeof(Rgba64P))
            {
                expected[i] = Unsafe.As<Rgba64P, TPixel>(ref Unsafe.AsRef(in pixels[i]));
                continue;
            }

            expected[i] = associatedDestination
                ? TPixel.FromAssociatedScaledVector4(pixels[i].ToAssociatedScaledVector4())
                : TPixel.FromUnassociatedScaledVector4(pixels[i].ToUnassociatedScaledVector4());
        }

        TestOperation(source, expected, (s, d) => this.Operations.FromRgba64PBytes(this.Configuration, s, d.GetSpan(), count));
    }

    /// <summary>
    /// Checks packed Rgba64P output against the vector form that matches the alpha representation of the source.
    /// </summary>
    /// <param name="count">The number of pixels.</param>
    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToRgba64PBytes(int count)
    {
        TPixel[] source = CreatePixelTestData(count);
        byte[] expected = new byte[count * 8];
        bool associatedSource = TPixel.GetPixelTypeInfo().AlphaRepresentation == PixelAlphaRepresentation.Associated;

        // A conversion to the same pixel format is a copy, so an Rgba64P source keeps every stored word.
        for (int i = 0; i < count; i++)
        {
            Rgba64P pixel = typeof(TPixel) == typeof(Rgba64P)
                ? Unsafe.As<TPixel, Rgba64P>(ref source[i])
                : associatedSource
                    ? Rgba64P.FromAssociatedScaledVector4(source[i].ToAssociatedScaledVector4())
                    : Rgba64P.FromUnassociatedScaledVector4(source[i].ToUnassociatedScaledVector4());
            MemoryMarshal.Write(expected.AsSpan(i * 8), in pixel);
        }

        TestOperation(source, expected, (s, d) => this.Operations.ToRgba64PBytes(this.Configuration, s, d.GetSpan(), count));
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

            expected[i] = TPixel.FromVector4(v);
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

            expected[i] = TPixel.FromScaledVector4(v);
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

        TPixel pixel = TPixel.FromRgba32(new Rgba32(0, 0, 0, alpha));

        Rgba32 dest = pixel.ToRgba32();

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
            (s, d) => this.Operations.FromVector4Destructive(this.Configuration, s, d.GetSpan()));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromScaledVector4(int count)
    {
        Vector4[] source = CreateVector4TestData(count);
        TPixel[] expected = CreateScaledExpectedPixelData(source);

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.FromScaledVector4Destructive(this.Configuration, s, d.GetSpan()));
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
            TPixel pixel = TPixel.FromUnassociatedVector4(source[i]);
            source[i] = pixel.ToAssociatedVector4();
            expected[i] = TPixel.FromAssociatedVector4(source[i]);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.FromAssociatedVector4Destructive(this.Configuration, s, d.GetSpan()));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromPremultipliedScaledVector4(int count)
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
            (s, d) => this.Operations.FromAssociatedScaledVector4Destructive(this.Configuration, s, d.GetSpan()));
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
            (s, d) => this.Operations.ToVector4(this.Configuration, s, d.GetSpan()));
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
            source[i] = TPixel.FromUnassociatedScaledVector4(boundaryValues[i]);
        }

        if (this.HasAssociatedAlpha)
        {
            // Associated floating-point formats can store color with zero alpha; matching destinations must retain it.
            source[boundaryValues.Length] = TPixel.FromAssociatedScaledVector4(new Vector4(2F, -1F, .5F, 0F));
        }

        PixelConverterTests.ReferenceImplementations.To<TPixel, TDestPixel>(source, expected);

        TestOperation(source, expected, (s, d) => this.Operations.To(this.Configuration, s, d.GetSpan()), false);
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToScaledVector4(int count)
    {
        TPixel[] source = CreateScaledPixelTestData(count);
        Vector4[] expected = CreateExpectedScaledVector4Data(source);

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.ToScaledVector4(this.Configuration, s, d.GetSpan()));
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
            expected[i] = source[i].ToAssociatedVector4();
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.ToAssociatedVector4(this.Configuration, s, d.GetSpan()));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToPremultipliedScaledVector4(int count)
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
        Vector4[] expected = CreateExpectedScaledVector4Data(source, (ref Vector4 v) => ExpectedAction(ref v));

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.ToAssociatedScaledVector4(this.Configuration, s, d.GetSpan()));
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

            expected[i] = TPixel.FromArgb32(new Argb32(source[i4 + 1], source[i4 + 2], source[i4 + 3], source[i4 + 0]));
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.FromArgb32Bytes(this.Configuration, s, d.GetSpan(), count));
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
            Argb32 argb = Argb32.FromScaledVector4(ToUnassociatedScaledVector4(source[i]));

            expected[i4] = argb.A;
            expected[i4 + 1] = argb.R;
            expected[i4 + 2] = argb.G;
            expected[i4 + 3] = argb.B;
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.ToArgb32Bytes(this.Configuration, s, d.GetSpan(), count));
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

            expected[i] = TPixel.FromBgr24(new Bgr24(source[i3 + 2], source[i3 + 1], source[i3]));
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.FromBgr24Bytes(this.Configuration, s, d.GetSpan(), count));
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
            Bgr24 bgr = Bgr24.FromScaledVector4(ToUnassociatedScaledVector4(source[i]));
            expected[i3] = bgr.B;
            expected[i3 + 1] = bgr.G;
            expected[i3 + 2] = bgr.R;
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.ToBgr24Bytes(this.Configuration, s, d.GetSpan(), count));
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

            expected[i] = TPixel.FromBgra32(new Bgra32(source[i4 + 2], source[i4 + 1], source[i4 + 0], source[i4 + 3]));
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.FromBgra32Bytes(this.Configuration, s, d.GetSpan(), count));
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
            Bgra32 bgra = Bgra32.FromScaledVector4(ToUnassociatedScaledVector4(source[i]));
            expected[i4] = bgra.B;
            expected[i4 + 1] = bgra.G;
            expected[i4 + 2] = bgra.R;
            expected[i4 + 3] = bgra.A;
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.ToBgra32Bytes(this.Configuration, s, d.GetSpan(), count));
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

            expected[i] = TPixel.FromAbgr32(new Abgr32(source[i4 + 3], source[i4 + 2], source[i4 + 1], source[i4 + 0]));
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.FromAbgr32Bytes(this.Configuration, s, d.GetSpan(), count));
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
            Abgr32 abgr = Abgr32.FromScaledVector4(ToUnassociatedScaledVector4(source[i]));
            expected[i4] = abgr.A;
            expected[i4 + 1] = abgr.B;
            expected[i4 + 2] = abgr.G;
            expected[i4 + 3] = abgr.R;
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.ToAbgr32Bytes(this.Configuration, s, d.GetSpan(), count));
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
            expected[i] = TPixel.FromBgra5551(bgra);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.FromBgra5551Bytes(this.Configuration, s, d.GetSpan(), count));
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
            Bgra5551 bgra = Bgra5551.FromScaledVector4(ToUnassociatedScaledVector4(source[i]));
            BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(offset), bgra.PackedValue);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.ToBgra5551Bytes(this.Configuration, s, d.GetSpan(), count));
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
            expected[i] = TPixel.FromBgr565(bgr);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.FromBgr565Bytes(this.Configuration, s, d.GetSpan(), count));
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
            Bgr565 bgr = Bgr565.FromScaledVector4(ToUnassociatedScaledVector4(source[i]));
            BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(offset), bgr.PackedValue);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.ToBgr565Bytes(this.Configuration, s, d.GetSpan(), count));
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
            expected[i] = TPixel.FromL8(source[i]);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.FromL8(this.Configuration, s, d.GetSpan()));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToL8(int count)
    {
        TPixel[] source = CreatePixelTestData(count);
        L8[] expected = new L8[count];

        for (int i = 0; i < count; i++)
        {
            expected[i] = L8.FromScaledVector4(ToUnassociatedScaledVector4(source[i]));
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.ToL8(this.Configuration, s, d.GetSpan()));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void FromL16(int count)
    {
        L16[] source = [.. CreateVector4TestData(count).Select(L16.FromVector4)];

        TPixel[] expected = new TPixel[count];

        for (int i = 0; i < count; i++)
        {
            expected[i] = TPixel.FromL16(source[i]);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.FromL16(this.Configuration, s, d.GetSpan()));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void ToL16(int count)
    {
        TPixel[] source = CreatePixelTestData(count);
        L16[] expected = new L16[count];

        for (int i = 0; i < count; i++)
        {
            expected[i] = L16.FromScaledVector4(ToUnassociatedScaledVector4(source[i]));
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.ToL16(this.Configuration, s, d.GetSpan()));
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
            expected[i] = TPixel.FromLa16(la);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.FromLa16Bytes(this.Configuration, s, d.GetSpan(), count));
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
            La16 la = La16.FromScaledVector4(ToUnassociatedScaledVector4(source[i]));
            MemoryMarshal.Write(expected.AsSpan(offset), in la);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.ToLa16Bytes(this.Configuration, s, d.GetSpan(), count));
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
            expected[i] = TPixel.FromLa32(la);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.FromLa32Bytes(this.Configuration, s, d.GetSpan(), count));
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
            La32 la = La32.FromScaledVector4(ToUnassociatedScaledVector4(source[i]));
            MemoryMarshal.Write(expected.AsSpan(offset), in la);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.ToLa32Bytes(this.Configuration, s, d.GetSpan(), count));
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

            expected[i] = TPixel.FromRgb24(new Rgb24(source[i3 + 0], source[i3 + 1], source[i3 + 2]));
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.FromRgb24Bytes(this.Configuration, s, d.GetSpan(), count));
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
            Rgb24 rgb = Rgb24.FromScaledVector4(ToUnassociatedScaledVector4(source[i]));
            expected[i3] = rgb.R;
            expected[i3 + 1] = rgb.G;
            expected[i3 + 2] = rgb.B;
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.ToRgb24Bytes(this.Configuration, s, d.GetSpan(), count));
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

            expected[i] = TPixel.FromRgba32(new Rgba32(source[i4 + 0], source[i4 + 1], source[i4 + 2], source[i4 + 3]));
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.FromRgba32Bytes(this.Configuration, s, d.GetSpan(), count));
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
            Rgba32 rgba = Rgba32.FromScaledVector4(ToUnassociatedScaledVector4(source[i]));
            expected[i4] = rgba.R;
            expected[i4 + 1] = rgba.G;
            expected[i4 + 2] = rgba.B;
            expected[i4 + 3] = rgba.A;
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.ToRgba32Bytes(this.Configuration, s, d.GetSpan(), count));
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
            expected[i] = TPixel.FromRgb48(MemoryMarshal.Cast<byte, Rgb48>(sourceSpan.Slice(i6, 6))[0]);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.FromRgb48Bytes(this.Configuration, s, d.GetSpan(), count));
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
            Rgb48 rgb = Rgb48.FromScaledVector4(ToUnassociatedScaledVector4(source[i]));
            MemoryMarshal.Write(expected.AsSpan(i6), in rgb);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.ToRgb48Bytes(this.Configuration, s, d.GetSpan(), count));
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
            expected[i] = TPixel.FromRgba64(MemoryMarshal.Cast<byte, Rgba64>(sourceSpan.Slice(i8, 8))[0]);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.FromRgba64Bytes(this.Configuration, s, d.GetSpan(), count));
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
            Rgba64 rgba = Rgba64.FromScaledVector4(ToUnassociatedScaledVector4(source[i]));
            MemoryMarshal.Write(expected.AsSpan(i8), in rgba);
        }

        TestOperation(
            source,
            expected,
            (s, d) => this.Operations.ToRgba64Bytes(this.Configuration, s, d.GetSpan(), count));
    }

    [Theory]
    [MemberData(nameof(ArraySizesData))]
    public void PackFromRgbPlanes(int count)
        => SimdUtilsTests.TestPackFromRgbPlanes<TPixel>(
            count,
            (r, g, b, actual) => PixelOperations<TPixel>.Instance.PackFromRgbPlanes(r, g, b, actual));

    public delegate void RefAction<T1>(ref T1 arg1);

    internal static Vector4[] CreateExpectedVector4Data(TPixel[] source, RefAction<Vector4> vectorModifier = null)
    {
        Vector4[] expected = new Vector4[source.Length];

        for (int i = 0; i < expected.Length; i++)
        {
            Vector4 v = source[i].ToVector4();

            vectorModifier?.Invoke(ref v);

            expected[i] = v;
        }

        return expected;
    }

    internal static Vector4[] CreateExpectedScaledVector4Data(TPixel[] source, RefAction<Vector4> vectorModifier = null)
    {
        Vector4[] expected = new Vector4[source.Length];

        for (int i = 0; i < expected.Length; i++)
        {
            Vector4 v = source[i].ToScaledVector4();

            vectorModifier?.Invoke(ref v);

            expected[i] = v;
        }

        return expected;
    }

    // The scalar conversion boundary owns representation-specific rounding. Byte-export tests compare each bulk operation with that scalar result.
    private static Vector4 ToUnassociatedScaledVector4(TPixel source) => source.ToUnassociatedScaledVector4();

    internal static void TestOperation<TSource, TDest>(
        TSource[] source,
        TDest[] expected,
        Action<TSource[], IMemoryOwner<TDest>> action,
        bool preferExactComparison = true)
        where TSource : struct
        where TDest : struct
    {
        using TestBuffers<TSource, TDest> buffers = new(source, expected, preferExactComparison);
        action(buffers.SourceBuffer, buffers.ActualDestBuffer);
        buffers.Verify();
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

            result[i] = TPixel.FromVector4(v);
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

            result[i] = TPixel.FromScaledVector4(v);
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

        public bool PreferExactComparison { get; }

        public TestBuffers(TSource[] source, TDest[] expectedDest, bool preferExactComparison = true)
        {
            this.SourceBuffer = source;
            this.ExpectedDestBuffer = expectedDest;
            this.ActualDestBuffer = Configuration.Default.MemoryAllocator.Allocate<TDest>(expectedDest.Length);
            this.PreferExactComparison = preferExactComparison;
        }

        public void Dispose() => this.ActualDestBuffer.Dispose();

        public void Verify()
        {
            int count = this.ExpectedDestBuffer.Length;

            if (typeof(TDest) == typeof(Vector4))
            {
                Span<Vector4> expected = MemoryMarshal.Cast<TDest, Vector4>(this.ExpectedDestBuffer.AsSpan());
                Span<Vector4> actual = MemoryMarshal.Cast<TDest, Vector4>(this.ActualDestBuffer.GetSpan());
                ApproximateFloatComparer comparer = new(TestEnvironment.Is64BitProcess ? 0.0001F : 0.001F);

                for (int i = 0; i < count; i++)
                {
                    Assert.Equal(expected[i], actual[i], comparer);
                }
            }
            else if (!this.PreferExactComparison && typeof(IPixel).IsAssignableFrom(typeof(TDest)))
            {
                Span<TDest> expected = this.ExpectedDestBuffer.AsSpan();
                Span<TDest> actual = this.ActualDestBuffer.GetSpan();

                if (IsComplexPixel())
                {
                    ApproximateFloatComparer comparer = new(TestEnvironment.Is64BitProcess ? 0.0001F : 0.001F);

                    for (int i = 0; i < count; i++)
                    {
                        Assert.Equal(((IPixel)expected[i]).ToScaledVector4(), ((IPixel)actual[i]).ToScaledVector4(), comparer);
                    }
                }
                else
                {
                    // SIMD and scalar conversion can select adjacent packed values at a quantization boundary.
                    int tolerance = Unsafe.SizeOf<TDest>() <= sizeof(ushort) ? 17 : 1;

                    for (int i = 0; i < count; i++)
                    {
                        Rgba32 expectedPixel = ((IPixel)expected[i]).ToRgba32();
                        Rgba32 actualPixel = ((IPixel)actual[i]).ToRgba32();
                        Assert.InRange(Math.Abs(expectedPixel.R - actualPixel.R), 0, tolerance);
                        Assert.InRange(Math.Abs(expectedPixel.G - actualPixel.G), 0, tolerance);
                        Assert.InRange(Math.Abs(expectedPixel.B - actualPixel.B), 0, tolerance);
                        Assert.InRange(Math.Abs(expectedPixel.A - actualPixel.A), 0, tolerance);
                    }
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

        // TODO: Figure out a means to use PixelTypeInfo here.
        private static bool IsComplexPixel() => default(TDest) switch
        {
            HalfSingle or HalfVector2 or L16 or La32 or NormalizedShort2 or Rg32 or Short2 => true,
            _ => Unsafe.SizeOf<TDest>() > sizeof(int),
        };
    }
}
